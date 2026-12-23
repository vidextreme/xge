// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace xg.editor
{
    public enum BuildSystem
    {
        Windows,
        Linux,
        MacOS,
    }

    // One named set of build settings: ProjectSettings/BuildProfiles/<name>.xbp, shared with the team. The guid keeps its
    // folder and history when the file is renamed. The "own" table holds the project settings this profile replaces; a key
    // that isn't there means the project's value. Keys this version doesn't know are kept.
    public sealed partial class BuildProfile
    {
        public const string Extension = ".xbp";
        public const string DevelopmentDefine = "DEVELOPMENT";
        public const string FirstVersion = "0.1.0";

        // Keys of the "own" table.
        public const string StartSceneKey = "startScene";
        public const string WindowTitleKey = "windowTitle";
        public const string IconKey = "icon";
        public const string WindowWidthKey = "windowWidth";
        public const string WindowHeightKey = "windowHeight";
        public const string StartsAsKey = "startsAs";
        public const string QualityTierKey = "qualityTier";
        public const string ResolutionKey = "resolution";

        private const string GuidKey = "guid";
        private const string SystemKey = "system";
        private const string BuildKey = "build";
        private const string DefinesKey = "defines";
        private const string ExcludedKitsKey = "excludedKits";
        private const string VersionKey = "version";
        private const string BuildNumberKey = "buildNumber";
        private const string ConsoleKey = "console";
        private const string AfterKey = "after";
        private const string ShowFolderKey = "showFolder";
        private const string ShortcutKey = "shortcut";
        private const string OwnKey = "own";

        private readonly JsonObject _root;

        private BuildProfile(string name, JsonObject root)
        {
            Name = name;
            _root = root;
        }

        // The file's name without its extension.
        public string Name { get; set; }

        public string Guid
        {
            get => Text(_root, GuidKey) ?? string.Empty;
            set => _root[GuidKey] = value;
        }

        public BuildSystem System
        {
            get => Text(_root, SystemKey) switch { "linux" => BuildSystem.Linux, "macos" => BuildSystem.MacOS, _ => BuildSystem.Windows };
            set => _root[SystemKey] = value.ToString().ToLowerInvariant();
        }

        // For testing: the DEVELOPMENT define and the scripts' debug symbols.
        public bool Development
        {
            get => Text(_root, BuildKey) == "development";
            set => _root[BuildKey] = value ? "development" : "release";
        }

        public IReadOnlyList<string> Defines
        {
            get => List(DefinesKey);
            set => _root[DefinesKey] = Array(value);
        }

        // Kits the game goes without. The ones left out are stored, so a kit added later is in every profile's games.
        public IReadOnlyList<string> ExcludedKits
        {
            get => List(ExcludedKitsKey);
            set => _root[ExcludedKitsKey] = Array(value);
        }

        public string Version
        {
            get => Text(_root, VersionKey) ?? string.Empty;
            set => _root[VersionKey] = value;
        }

        public int BuildNumber
        {
            get => Number(_root, BuildNumberKey) ?? 0;
            set => _root[BuildNumberKey] = value;
        }

        // A console window with the log, next to the game's own.
        public bool Console
        {
            get => Flag(_root, ConsoleKey);
            set => _root[ConsoleKey] = value;
        }

        public bool ShowFolder
        {
            get => _root[AfterKey] is JsonObject after && Flag(after, ShowFolderKey);
            set => Table(AfterKey)[ShowFolderKey] = value;
        }

        // A shortcut next to a Linux game, to double-click.
        public bool Shortcut
        {
            get => _root[AfterKey] is JsonObject after && Flag(after, ShortcutKey);
            set => Table(AfterKey)[ShortcutKey] = value;
        }

        public bool Owns(string key) => _root[OwnKey] is JsonObject own && own.ContainsKey(key);

        public string? OwnText(string key) => _root[OwnKey] is JsonObject own ? Text(own, key) : null;

        public int? OwnNumber(string key) => _root[OwnKey] is JsonObject own ? Number(own, key) : null;

        public void SetOwn(string key, string value) => Table(OwnKey)[key] = value;

        public void SetOwn(string key, int value) => Table(OwnKey)[key] = value;

        // Goes back to the project's value.
        public void ClearOwn(string key) => (_root[OwnKey] as JsonObject)?.Remove(key);

        // Every define the scripts compile with.
        public IReadOnlyList<string> ScriptDefines =>
            (Development ? new[] { DevelopmentDefine } : global::System.Array.Empty<string>()).Concat(Defines).Distinct(StringComparer.Ordinal).ToList();

        // Names the folder this profile's scripts compile into. Profiles with the same define and kit choices share one.
        public string ScriptKey
        {
            get
            {
                string kind = Development ? "development" : "release";
                IEnumerable<string> parts = Defines.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(d => "d:" + d)
                    .Concat(ExcludedKits.Select(k => k.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).Select(k => "k:" + k));
                string text = string.Join('\n', parts);
                return text.Length == 0 ? kind : kind + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();
            }
        }

        // The project's settings with this profile's own values in their place.
        public GameSettingsData Apply(GameSettingsData project) => project with
        {
            StartScene = OwnText(StartSceneKey) ?? project.StartScene,
            WindowTitle = OwnText(WindowTitleKey) is { Length: > 0 } title ? title : project.WindowTitle,
            Icon = OwnText(IconKey) ?? project.Icon,
            WindowWidth = OwnNumber(WindowWidthKey) ?? project.WindowWidth,
            WindowHeight = OwnNumber(WindowHeightKey) ?? project.WindowHeight,
            StartsAs = OwnText(StartsAsKey) ?? project.StartsAs,
            RenderTier = OwnText(QualityTierKey) ?? project.RenderTier,
            Version = Version,
            BuildNumber = BuildNumber,
        };

        public BuildProfile Clone() => new(Name, (JsonObject)_root.DeepClone());

        // The same settings as a profile of its own.
        public BuildProfile Copy(string name) => new(name, (JsonObject)_root.DeepClone()) { Guid = NewGuid() };

        public string ToJSON() => JSONFile.Serialize(_root);

        public static string NewGuid() => global::System.Guid.NewGuid().ToString("N");

        public static BuildProfile Create(string name, BuildSystem system, bool development = false)
        {
            BuildProfile profile = new(name, new JsonObject())
            {
                Guid = NewGuid(),
                System = system,
                Development = development,
                Defines = global::System.Array.Empty<string>(),
                ExcludedKits = global::System.Array.Empty<string>(),
                Version = FirstVersion,
                BuildNumber = 1,
                Console = development,
                ShowFolder = false,
                Shortcut = true,
            };
            profile._root[OwnKey] = new JsonObject();
            return profile;
        }

        // The profile of a project that has none yet. Its guid is always the same, so it keeps its folder and history once
        // it is saved.
        public static BuildProfile Default(BuildSystem system)
        {
            BuildProfile profile = Create(SystemName(system) + " Release", system);
            profile.Guid = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("xge.build-profile." + profile.Name)))[..32].ToLowerInvariant();
            return profile;
        }

        // Throws JsonException, or InvalidDataException when the text isn't a JSON object.
        public static BuildProfile Parse(string name, string text) =>
            new(name, JSONFile.Deserialize<JsonNode>(text) as JsonObject ?? throw new InvalidDataException("The file isn't a JSON object"));

        public static BuildSystem CurrentSystem => OperatingSystem.IsWindows() ? BuildSystem.Windows : OperatingSystem.IsMacOS() ? BuildSystem.MacOS : BuildSystem.Linux;

        public static string SystemName(BuildSystem system) => system == BuildSystem.MacOS ? "macOS" : system.ToString();

        // Why a define can't be added, or null.
        public string? DefineProblem(string define)
        {
            if (!DefinePattern().IsMatch(define))
                return "Use letters, digits and _, and start with a letter or _";
            if (define is "XGE_EDITOR" or "DEBUG" or "TRACE" or "RELEASE" or DevelopmentDefine)
                return define + " is set by the build";
            return Defines.Contains(define) ? define + " is already there" : null;
        }

        [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
        private static partial Regex DefinePattern();

        private JsonObject Table(string key)
        {
            if (_root[key] is not JsonObject table)
                _root[key] = table = new JsonObject();
            return table;
        }

        private List<string> List(string key) =>
            _root[key] is JsonArray array ? array.Select(n => n is JsonValue v && v.TryGetValue(out string? text) ? text : null).OfType<string>().Where(s => s.Length > 0).ToList() : new List<string>();

        private static JsonArray Array(IEnumerable<string> values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)).ToArray());

        private static string? Text(JsonObject table, string key) => table[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

        private static int? Number(JsonObject table, string key) => table[key] is JsonValue value && value.TryGetValue(out int number) ? number : null;

        private static bool Flag(JsonObject table, string key) => table[key] is JsonValue value && value.TryGetValue(out bool on) && on;
    }
}
