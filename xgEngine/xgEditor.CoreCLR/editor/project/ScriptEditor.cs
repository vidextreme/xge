// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using xg;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    public enum ScriptEditorKind
    {
        Auto,
        VisualStudio,
        VSCode,
        Rider,
        System,
    }

    // Opens scripts and shaders in the external script editor (Editor > Interface "External Script Editor"): the
    // project's solution (or folder, for VS Code) comes up with the file in front. Auto picks Visual Studio, then
    // VS Code, then Rider, then the file's default app. Without a project every file opens with its default app.
    public static class ScriptEditor
    {
        public const string SettingKey = "scriptEditor";

        public static readonly string[] Labels = ["Auto", "Visual Studio", "VS Code", "Rider", "System Default"];
        private static readonly string[] _keys = ["auto", "vs", "vscode", "rider", "system"];

        private static string? _devenv;
        private static string? _code;
        private static string? _rider;
        private static string _devenvName = "Visual Studio";
        private static string? _devenvVersion;
        private static string? _codeVersion;
        private static string? _riderVersion;
        private static bool _detected;

        public static ScriptEditorKind Kind { get; set; } = ScriptEditorKind.Auto;

        public static ScriptEditorKind Parse(string key)
        {
            int index = Array.IndexOf(_keys, key.ToLowerInvariant());
            return index < 0 ? ScriptEditorKind.Auto : (ScriptEditorKind)index;
        }

        public static string KeyOf(ScriptEditorKind kind) => _keys[(int)kind];

        // The dropdown entries: each editor with the installed version, Auto with the editor it picks.
        public static string[] ChoiceLabels()
        {
            Detect();
            string[] items = new string[Labels.Length];
            for (int i = 1; i < items.Length; i++)
                items[i] = DisplayName((ScriptEditorKind)i);
            items[0] = $"Auto ({DisplayName(Resolve(ScriptEditorKind.Auto))})";
            return items;
        }

        public static string DisplayName(ScriptEditorKind kind)
        {
            Detect();
            return kind switch
            {
                ScriptEditorKind.VisualStudio => _devenv is null ? "Visual Studio (not installed)" : WithVersion(_devenvName, _devenvVersion),
                ScriptEditorKind.VSCode => _code is null ? "VS Code (not installed)" : WithVersion("VS Code", _codeVersion),
                ScriptEditorKind.Rider => _rider is null ? "Rider (not installed)" : WithVersion("Rider", _riderVersion),
                _ => Labels[(int)kind],
            };
        }

        private static string WithVersion(string name, string? version) => string.IsNullOrEmpty(version) ? name : $"{name} {version}";

        public static void Open(string fullPath, int line = 0)
        {
            ProjectInfo? project = ProjectService.Current;
            ScriptEditorKind kind = project is null ? ScriptEditorKind.System : Resolve(Kind);
            string shown = project is null ? Path.GetFileName(fullPath) : Path.GetRelativePath(project.Root, fullPath).Replace('\\', '/');
            try
            {
                switch (kind)
                {
                    case ScriptEditorKind.VisualStudio:
                        OpenVisualStudio(project!, fullPath);
                        break;
                    case ScriptEditorKind.VSCode:
                        Start(_code!, project!.Root, "-g", line > 0 ? $"{fullPath}:{line}" : fullPath);
                        break;
                    case ScriptEditorKind.Rider:
                        if (line > 0)
                            Start(_rider!, project!.SlnxPath, "--line", line.ToString(), fullPath);
                        else
                            Start(_rider!, project!.SlnxPath, fullPath);
                        break;
                    default:
                        Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
                        break;
                }
                Debug.Log(kind == ScriptEditorKind.System
                    ? $"[Scripts] Opening {shown}"
                    : $"[Scripts] Opening {shown} in {DisplayName(kind)} ({project!.Name}.slnx)");
            }
            catch (Exception e)
            {
                Debug.LogError($"[Scripts] Could not open {shown} in {DisplayName(kind)}: {e.Message}");
            }
        }

        // The editor scripts open in: the setting, or what Auto picks.
        public static ScriptEditorKind Current => Resolve(Kind);

        private static ScriptEditorKind Resolve(ScriptEditorKind kind)
        {
            Detect();
            return kind switch
            {
                ScriptEditorKind.VisualStudio when _devenv is not null => kind,
                ScriptEditorKind.VSCode when _code is not null => kind,
                ScriptEditorKind.Rider when _rider is not null => kind,
                ScriptEditorKind.Auto when _devenv is not null => ScriptEditorKind.VisualStudio,
                ScriptEditorKind.Auto when _code is not null => ScriptEditorKind.VSCode,
                ScriptEditorKind.Auto when _rider is not null => ScriptEditorKind.Rider,
                _ => ScriptEditorKind.System,
            };
        }

        // Visual Studio: a running instance that has the solution open gets the file (/edit); otherwise a new instance
        // opens the solution, and the file follows with /edit once its window shows the solution (up to 2 minutes).
        private static void OpenVisualStudio(ProjectInfo project, string fullPath)
        {
            ProjectFiles.Generate(project);
            if (IsSolutionOpen(project.Name))
            {
                Start(_devenv!, "/edit", fullPath);
                return;
            }
            Start(_devenv!, project.SlnxPath);
            string devenv = _devenv!;
            string name = project.Name;
            Task.Run(async () =>
            {
                Stopwatch clock = Stopwatch.StartNew();
                while (clock.Elapsed < TimeSpan.FromMinutes(2))
                {
                    await Task.Delay(1000);
                    if (!IsSolutionOpen(name))
                        continue;
                    await Task.Delay(1500);
                    try
                    {
                        Start(devenv, "/edit", fullPath);
                    }
                    catch (Exception e)
                    {
                        Debug.LogError($"[Scripts] Could not open {Path.GetFileName(fullPath)} in Visual Studio: {e.Message}");
                    }
                    return;
                }
                Debug.LogWarning($"[Scripts] Visual Studio did not open {name}.slnx within 2 minutes; {Path.GetFileName(fullPath)} was not opened");
            });
        }

        private static bool IsSolutionOpen(string name)
        {
            Regex word = new($@"(^|[\s\-]){Regex.Escape(name)}([\s\-]|$)", RegexOptions.IgnoreCase);
            foreach (Process process in Process.GetProcessesByName("devenv"))
            {
                using (process)
                {
                    try
                    {
                        if (word.IsMatch(process.MainWindowTitle))
                            return true;
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }
            return false;
        }

        private static void Start(string exe, params string[] args)
        {
            ProcessStartInfo info = new(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in args)
                info.ArgumentList.Add(arg);
            Process.Start(info)?.Dispose();
        }

        private static void Detect()
        {
            if (_detected)
                return;
            _detected = true;
            _devenv = FindVisualStudio();
            _code = FindOnPath("code.cmd") ?? FirstExisting(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "bin", "code.cmd"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "bin", "code.cmd"));
            if (_code is not null)
                _codeVersion = FileVersion(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(_code)!)!, "Code.exe"));
            _rider = FindRider();
            if (_rider is not null)
                _riderVersion = RiderVersion(_rider);
        }

        private static string? FileVersion(string exe)
        {
            try
            {
                if (!File.Exists(exe))
                    return null;
                string? version = FileVersionInfo.GetVersionInfo(exe).ProductVersion;
                return string.IsNullOrWhiteSpace(version) ? null : version.Split('+', ' ')[0];
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Rider keeps its marketing version in product-info.json next to bin/.
        private static string? RiderVersion(string rider)
        {
            try
            {
                string info = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(rider)!)!, "product-info.json");
                if (File.Exists(info))
                {
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(info));
                    if (document.RootElement.TryGetProperty("version", out JsonElement version))
                        return version.GetString();
                }
            }
            catch (Exception)
            {
            }
            return FileVersion(rider);
        }

        private static string? FindVisualStudio()
        {
            string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
            if (!File.Exists(vswhere))
                return null;
            try
            {
                ProcessStartInfo info = new(vswhere) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (string arg in new[] { "-latest", "-format", "json", "-utf8" })
                    info.ArgumentList.Add(arg);
                info.StandardOutputEncoding = System.Text.Encoding.UTF8;
                using Process? process = Process.Start(info);
                if (process is null)
                    return null;
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(5000);
                using JsonDocument document = JsonDocument.Parse(output);
                if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
                    return null;
                JsonElement instance = document.RootElement[0];
                string path = instance.TryGetProperty("productPath", out JsonElement product) ? product.GetString() ?? string.Empty : string.Empty;
                if (!path.EndsWith("devenv.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                    return null;
                if (instance.TryGetProperty("displayName", out JsonElement display) && display.GetString() is { Length: > 0 } displayName)
                    _devenvName = displayName;
                if (instance.TryGetProperty("catalog", out JsonElement catalog) && catalog.TryGetProperty("productDisplayVersion", out JsonElement shown))
                    _devenvVersion = shown.GetString();
                else if (instance.TryGetProperty("installationVersion", out JsonElement installed))
                    _devenvVersion = installed.GetString();
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string? FindRider()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string? direct = FirstExisting(
                Path.Combine(local, "Programs", "Rider", "bin", "rider64.exe"),
                Path.Combine(local, "JetBrains", "Toolbox", "scripts", "rider.cmd"));
            if (direct is not null)
                return direct;
            string jetbrains = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "JetBrains");
            if (!Directory.Exists(jetbrains))
                return null;
            return Directory.GetDirectories(jetbrains, "JetBrains Rider*")
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, "bin", "rider64.exe"))
                .FirstOrDefault(File.Exists);
        }

        private static string? FindOnPath(string file)
        {
            foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(folder.Trim('"'), file);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException)
                {
                }
            }
            return null;
        }

        private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);
    }

    // Finds the script that declares a component type: types from the project's own assemblies (searched in the whole
    // index) and from active kits' assemblies (searched under the kit's root). Results are cached per asset index version.
    public static class ScriptLocator
    {
        public readonly record struct ScriptFile(string FullPath, int Line, string RelPath = "");

        private static readonly Dictionary<string, ScriptFile?> _cache = new();
        private static int _version = -1;

        public static bool IsProjectType(Type type)
        {
            ProjectInfo? project = ProjectService.Current;
            string? assembly = type.Assembly.GetName().Name;
            return project is not null && assembly is not null &&
                (assembly == project.ScriptAssemblyName || assembly == project.Name + ".Editor");
        }

        // The active kit whose assembly defines the type, or null.
        public static Kit? KitOf(Type type)
        {
            string? name = type.Assembly.GetName().Name;
            if (name is null)
                return null;
            foreach (Kit kit in KitService.Kits)
                if (kit.Active && kit.Assemblies.Any(a => string.Equals(Path.GetFileNameWithoutExtension(a.Output), name, StringComparison.OrdinalIgnoreCase)))
                    return kit;
            return null;
        }

        public static ScriptFile? Find(Type type)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            string? scope = null;
            if (!IsProjectType(type))
            {
                if (KitOf(type) is not { } kit)
                    return null;
                scope = kit.RelRoot;
            }
            if (assets.Index.Version != _version)
            {
                _cache.Clear();
                _version = assets.Index.Version;
            }
            string key = type.FullName ?? type.Name;
            if (_cache.TryGetValue(key, out ScriptFile? cached) && (cached is null || File.Exists(cached.Value.FullPath)))
                return cached;
            ScriptFile? found = Search(assets.Index, PlainName(type.Name), scope);
            _cache[key] = found;
            return found;
        }

        private static ScriptFile? Search(AssetIndex index, string name, string? scope)
        {
            Regex declaration = new($@"\b(class|struct|record|interface)\s+{Regex.Escape(name)}\b");
            ScriptFile? fallback = null;
            foreach (AssetEntry entry in index.Entries)
            {
                if (entry.Kind != AssetKind.Script || (scope is not null && !entry.RelPath.StartsWith(scope + "/", StringComparison.OrdinalIgnoreCase)))
                    continue;
                bool named = Path.GetFileNameWithoutExtension(entry.FullPath).Equals(name, StringComparison.OrdinalIgnoreCase);
                if (!named && fallback is not null)
                    continue;
                int line = DeclarationLine(entry.FullPath, declaration);
                if (line <= 0)
                    continue;
                if (named)
                    return new ScriptFile(entry.FullPath, line, entry.RelPath);
                fallback = new ScriptFile(entry.FullPath, line, entry.RelPath);
            }
            return fallback;
        }

        private static int DeclarationLine(string path, Regex declaration)
        {
            try
            {
                int number = 0;
                foreach (string line in File.ReadLines(path))
                {
                    ++number;
                    if (declaration.IsMatch(line) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                        return number;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            return 0;
        }

        private static string PlainName(string name)
        {
            int tick = name.IndexOf('`');
            return tick < 0 ? name : name[..tick];
        }
    }
}
