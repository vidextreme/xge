// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace xg.editor
{
    // Which side of the editor a kit or kit assembly is for. Both only describes a kit whose assemblies differ.
    public enum KitPlatform
    {
        Runtime,
        Editor,
        Both,
    }

    public enum KitType
    {
        Folder,
        Dll,
        Git,
    }

    // The JSON style of kit files: camelCase keys and enum names, the project's indent and line endings.
    public static class KitJSON
    {
        public static readonly JsonSerializerOptions Options = new(JSONFile.Options)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options) + "\r\n";

        public static T? Deserialize<T>(string text) => JsonSerializer.Deserialize<T>(text, Options);

        public static T? Read<T>(string path) => Deserialize<T>(JSONFile.ReadShared(path));

        public static bool Write<T>(string path, T value) => JSONFile.WriteText(path, Serialize(value));
    }

    // What the editor shows for a kit; never a file. A folder kit is named after its folder, a DLL kit after its DLL;
    // versions and descriptions come from the .xgk files (the DLL's assembly info for DLL kits).
    public sealed class KitInfo
    {
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public KitPlatform Platform { get; set; } = KitPlatform.Runtime;
        // The kit's .xgk files, relative to the kit folder ("Runtime/Weather.Runtime.xgk").
        public List<string> Assemblies { get; set; } = new();

        // A folder kit: its name, the version its .xgk files share (empty when they differ) and the first description.
        public static KitInfo From(string name, IEnumerable<(string Path, KitAssembly Assembly)> assemblies)
        {
            List<(string Path, KitAssembly Assembly)> list = assemblies.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
            List<string> versions = list.Select(x => x.Assembly.Version).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            return new KitInfo
            {
                Name = name,
                Version = versions.Count == 1 ? versions[0] : string.Empty,
                Description = list.Select(x => x.Assembly.Description).FirstOrDefault(d => d.Length > 0) ?? string.Empty,
                Platform = list.Count > 0 ? KitRules.PlatformOf(list.Select(x => x.Assembly)) : KitPlatform.Runtime,
                Assemblies = list.Select(x => x.Path).ToList(),
            };
        }

        // A DLL kit: the .xgk its build embedded (or the one next to a native DLL).
        public static KitInfo From(KitAssembly xgk) => new()
        {
            Name = xgk.Name,
            Version = xgk.Version,
            Description = xgk.Description,
            Platform = xgk.Platform,
        };
    }

    // A .xgk file: one assembly of a kit folder, built from every script in the folder the .xgk is in and its subfolders,
    // except subfolders that have their own .xgk. Its name is the built DLL's name, like a Unity .asmdef.
    public sealed class KitAssembly
    {
        public const string Extension = ".xgk";

        public string Name { get; set; } = string.Empty;
        // The built DLL's assembly version and description.
        public string Version { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        // Runtime or Editor (Both is not an assembly platform).
        public KitPlatform Platform { get; set; } = KitPlatform.Runtime;
        // Not stored: the folder of the .xgk relative to the kit folder ("" = the kit root), which it compiles.
        [JsonIgnore]
        public string IncludeFolder { get; set; } = string.Empty;
        // Referenced by the project's scripts without asking (runtime assemblies by the runtime scripts, editor ones by
        // the editor scripts).
        public bool AutoReferenced { get; set; } = true;
        public bool AllowUnsafe { get; set; }
        // Embeds the include folder's assets (with their .xmd metas) so the built DLL carries them.
        public bool EmbedAssets { get; set; } = true;
        public List<string> References { get; set; } = new();
        public List<string> Defines { get; set; } = new();
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        [JsonIgnore]
        public bool IsEditor => Platform == KitPlatform.Editor;

        public static KitAssembly Parse(string json) => KitJSON.Deserialize<KitAssembly>(json) ?? new KitAssembly();
        public static KitAssembly Read(string path) => Parse(JSONFile.ReadShared(path));
        public bool Write(string path) => KitJSON.Write(path, this);
        public KitAssembly Clone() => Parse(KitJSON.Serialize(this));
    }

    // How a script-module kit joins the engine's module tree while it is enabled.
    public sealed class KitScriptModule
    {
        public bool Attach { get; set; } = true;
        public string Id { get; set; } = string.Empty;
        public string Parent { get; set; } = "game.kernel";
        public string? Group { get; set; }
        // The DLL to load, relative to the kit's Library folder.
        public string File { get; set; } = string.Empty;
    }

    // A kit file copied into Assets: where it went, the kit version it came from and the file's hash then.
    public sealed class KitCopy
    {
        public string Target { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
    }

    // One installed kit in ProjectSettings/Kits.json.
    public sealed class KitEntry
    {
        private Dictionary<string, KitCopy> _copies = new(StringComparer.OrdinalIgnoreCase);

        public string Id { get; set; } = string.Empty;
        public KitType Type { get; set; }
        // Folder kits: the folder, project-relative ("Kits/Weather"). DLL kits: where it was imported from. Git: the URL.
        public string Source { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public KitPlatform Platform { get; set; }
        // Where Copy puts the kit's assets in Assets ("Assets/Weather"), also matched against Assets for overrides;
        // null = Assets/Kits/<name>.
        public string? Mount { get; set; }
        // DLL kits: the imported files in Library/Kits/<id>/ with their SHA-1, so a teammate's different DLL is noticed.
        public List<KitFile> Files { get; set; } = new();
        public KitScriptModule? ScriptModule { get; set; }
        // Kit-relative asset path -> its copy in Assets.
        public Dictionary<string, KitCopy> Copies
        {
            get => _copies;
            set => _copies = new Dictionary<string, KitCopy>(value ?? new(), StringComparer.OrdinalIgnoreCase);
        }
        // Kit-relative paths whose conflict with an Assets file the user chose to stop hearing about.
        public List<string>? IgnoredConflicts { get; set; }
        // DLL kits of the user's list: Source itself is loaded, not a copy of it.
        public bool? InPlace { get; set; }
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }
    }

    public sealed class KitFile
    {
        public string Name { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
        public KitPlatform Platform { get; set; }
        public bool Native { get; set; }
    }

    // <project>/UserSettings/Kits.json: the user's own kits that are switched off in this project.
    public sealed class KitSwitches
    {
        public int Version { get; set; } = 1;
        public List<string> Off { get; set; } = new();
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        public bool IsOff(string id) => Off.Contains(id, StringComparer.OrdinalIgnoreCase);

        public void Set(string id, bool on)
        {
            Off.RemoveAll(o => string.Equals(o, id, StringComparison.OrdinalIgnoreCase));
            if (!on)
                Off.Add(id);
        }

        public static KitSwitches Parse(string json) => KitJSON.Deserialize<KitSwitches>(json) ?? new KitSwitches();
        public static KitSwitches Read(string path) => File.Exists(path) ? Parse(JSONFile.ReadShared(path)) : new KitSwitches();
        public bool Write(string path) => KitJSON.Write(path, this);
    }

    // Where a user kit's files are: a full path, or $(EditorFolder)/... for one in the running editor's own folder, so
    // each engine build loads the kit it was built with.
    public static class KitSource
    {
        public const string EditorFolder = "$(EditorFolder)";

        public static string Store(string full, string editorFolder)
        {
            full = Path.GetFullPath(full);
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(editorFolder)) + Path.DirectorySeparatorChar;
            string source = full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? EditorFolder + "/" + full[root.Length..] : full;
            return source.Replace('\\', '/');
        }

        public static string Resolve(string source, string editorFolder) =>
            Path.GetFullPath(source.StartsWith(EditorFolder + "/", StringComparison.Ordinal) ? Path.Combine(editorFolder, source[(EditorFolder.Length + 1)..]) : source);
    }

    // ProjectSettings/Kits.json: the project's kits, shared by the team. The user's own kits are in a file of the same
    // form in their settings folder.
    public sealed class KitRegistry
    {
        public const string FileName = "Kits.json";

        public int Version { get; set; } = 1;
        public List<KitEntry> Kits { get; set; } = new();
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        public KitEntry? Find(string id) => Kits.FirstOrDefault(k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));

        public static KitRegistry Parse(string json) => KitJSON.Deserialize<KitRegistry>(json) ?? new KitRegistry();

        // A missing file is an empty registry; an unreadable one throws (never overwrite it).
        public static KitRegistry Read(string path) => File.Exists(path) ? Parse(JSONFile.ReadShared(path)) : new KitRegistry();

        public bool Write(string path) => KitJSON.Write(path, this);
    }

    // The checks shared by the Create Kit Folder dialog, the .xgk property view and the build.
    public static partial class KitRules
    {
        // The SDK assemblies only the editor has.
        public static readonly IReadOnlyList<string> EditorSdkReferences = new[] { "xgEditorKit.Managed", "xgImUIKit.Managed", "xgEditor.CoreCLR" };
        public static readonly IReadOnlyList<string> RuntimeSdkReferences = new[] { "xgSharedKit.Managed" };

        [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)*$")]
        private static partial Regex KitNamePattern();

        [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
        private static partial Regex DottedIdentifier();

        [GeneratedRegex(@"^\d+(\.\d+){0,3}([\-+][0-9A-Za-z\.\-]+)?$")]
        private static partial Regex VersionPattern();

        public static bool IsEditorSdkReference(string name) =>
            EditorSdkReferences.Any(r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.Replace(".Managed", string.Empty), name, StringComparison.OrdinalIgnoreCase));

        // A kit only one person has can't be part of the game or of what the team shares.
        public static string? ValidateUserKit(IEnumerable<KitPlatform> assemblies) =>
            assemblies.Any(p => p != KitPlatform.Editor) ? "Your own kits are for the editor only; add a runtime kit to the project" : null;

        // The module a script-module kit starts under: one that uses the editor itself has to stop before it does.
        public static string DefaultParent(KitPlatform platform, IEnumerable<string> references) =>
            platform != KitPlatform.Editor ? "game.kernel"
            : references.Contains("xgEditor.CoreCLR", StringComparer.OrdinalIgnoreCase) ? "editor" : "editor.kernel";

        public static string? ValidateKitName(string name)
        {
            if (name.Length == 0)
                return "Enter a kit name";
            if (name.Length > 64)
                return "Use at most 64 characters";
            if (!KitNamePattern().IsMatch(name))
                return "Use letters, digits, dots and underscores";
            return null;
        }

        public static string? ValidateVersion(string version) =>
            VersionPattern().IsMatch(version) ? null : "Use a version like 1.0.0";

        public static string? ValidateAssemblyName(string name)
        {
            if (name.Length == 0)
                return "Enter an assembly name";
            return DottedIdentifier().IsMatch(name) ? null : $"'{name}' isn't a valid assembly name (letters, digits, '_' and dots)";
        }

        public static string? ValidateIncludeFolder(string folder)
        {
            string path = NormalizeFolder(folder);
            if (path.Length == 0)
                return null;
            if (Path.IsPathRooted(folder) || path.Split('/').Any(p => p is ".." or "."))
                return "Use a folder inside the kit";
            return path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ? "The folder name has invalid characters" : null;
        }

        public static string NormalizeFolder(string folder) => folder.Replace('\\', '/').Trim().Trim('/');

        // Every problem with a kit's assemblies, in the order the dialog shows them; empty = fine.
        public static List<string> ValidateAssemblies(IReadOnlyList<KitAssembly> assemblies)
        {
            List<string> errors = new();
            if (assemblies.Count == 0)
            {
                errors.Add("Turn on at least one assembly");
                return errors;
            }
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> editorNames = new(assemblies.Where(a => a.IsEditor).Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < assemblies.Count; i++)
            {
                KitAssembly assembly = assemblies[i];
                if (assembly.Platform == KitPlatform.Both)
                    errors.Add($"{assembly.Name}: an assembly is Editor or Runtime");
                if (ValidateAssemblyName(assembly.Name) is string nameError)
                    errors.Add(nameError);
                else if (!names.Add(assembly.Name))
                    errors.Add($"Two assemblies are named {assembly.Name}");
                if (ValidateIncludeFolder(assembly.IncludeFolder) is string folderError)
                    errors.Add($"{assembly.Name}: {folderError}");
                if (!assembly.IsEditor)
                {
                    foreach (string reference in assembly.References)
                        if (IsEditorSdkReference(reference) || editorNames.Contains(reference))
                            errors.Add($"{assembly.Name} is a runtime assembly; it can't reference the editor assembly {reference}");
                }
                for (int j = 0; j < i; j++)
                {
                    string a = NormalizeFolder(assemblies[j].IncludeFolder);
                    string b = NormalizeFolder(assembly.IncludeFolder);
                    if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                        errors.Add($"{assemblies[j].Name} and {assembly.Name} are in the same folder {(b.Length > 0 ? b + "/" : "(the kit root)")}");
                }
                foreach (string reference in assembly.References)
                    if (string.Equals(reference, assembly.Name, StringComparison.OrdinalIgnoreCase))
                        errors.Add($"{assembly.Name} references itself");
            }
            return errors;
        }

        // Editor when every assembly is Editor, Runtime when every one is Runtime, otherwise Both.
        public static KitPlatform PlatformOf(IEnumerable<KitAssembly> assemblies) => PlatformOf(assemblies.Select(a => a.Platform));

        public static KitPlatform PlatformOf(IEnumerable<KitPlatform> platforms)
        {
            bool editor = false;
            bool runtime = false;
            foreach (KitPlatform platform in platforms)
            {
                editor |= platform is KitPlatform.Editor or KitPlatform.Both;
                runtime |= platform is KitPlatform.Runtime or KitPlatform.Both;
            }
            return editor && runtime ? KitPlatform.Both : editor ? KitPlatform.Editor : KitPlatform.Runtime;
        }

        // The default assemblies of a new kit folder: "<Name>.Editor" in Editor/ and "<Name>" in Runtime/.
        public static KitAssembly DefaultAssembly(string kitName, KitPlatform platform)
        {
            string name = ValidateKitName(kitName) is null ? kitName : ToIdentifier(kitName);
            bool editor = platform == KitPlatform.Editor;
            return new KitAssembly
            {
                Name = name + (editor ? ".Editor" : ".Runtime"),
                Version = "0.1.0",
                Platform = editor ? KitPlatform.Editor : KitPlatform.Runtime,
                IncludeFolder = editor ? "Editor" : "Runtime",
                AutoReferenced = !editor,
                References = new List<string> { editor ? "xgEditorKit.Managed" : "xgSharedKit.Managed" },
                Defines = editor ? new List<string> { "XG_EDITOR" } : new List<string>(),
            };
        }

        public static bool IsVersion(string version) => Regex.IsMatch(version, @"^\d+\.\d+\.\d+$");

        public static string ToIdentifier(string name)
        {
            System.Text.StringBuilder builder = new();
            foreach (char c in name)
                if (char.IsLetterOrDigit(c) || c == '_')
                    builder.Append(c);
            if (builder.Length == 0)
                return "Kit";
            return char.IsDigit(builder[0]) ? "_" + builder : builder.ToString();
        }

        // Compares dotted versions numerically ("1.10" > "1.9"); text after '-' or '+' is ignored.
        public static int CompareVersions(string a, string b)
        {
            static int[] Parts(string v) => v.Split('-', '+')[0].Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToArray();
            int[] x = Parts(a);
            int[] y = Parts(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int left = i < x.Length ? x[i] : 0;
                int right = i < y.Length ? y[i] : 0;
                if (left != right)
                    return left.CompareTo(right);
            }
            return 0;
        }
    }
}
