// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.imui;
using xg.math;

namespace xgHub.CoreCLR
{
    // One module entry of a gameconfig's ScriptModules, read the way xge reads it: a string is a path, an object has
    // path / group / paused / children, and an entry without a path (or null) is a null node.
    public sealed record ConfigModule(string Id, string Path, string Group, bool Paused, int Depth, bool Missing)
    {
        public bool IsNull => Path.Length == 0;
        public bool IsCoreCLR => System.IO.Path.GetFileName(Path).Contains(".CoreCLR.", StringComparison.Ordinal);
        public string Host => IsNull ? "Null" : IsCoreCLR ? "CoreCLR" : "Native";
    }

    public sealed class ConfigPreview
    {
        public string Path { get; init; } = string.Empty;
        public string? Error { get; init; }
        public List<string> Warnings { get; } = new();
        public List<ConfigModule> Modules { get; } = new();
        public string Renderer { get; set; } = string.Empty;
        public string Project { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;

        private static readonly JsonDocumentOptions _documentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        public static JsonObject? ReadDocument(string path, out string? error)
        {
            error = null;
            try
            {
                if (JsonNode.Parse(File.ReadAllText(path), null, _documentOptions) is JsonObject document)
                    return document;
                error = "The file isn't a JSON object";
            }
            catch (JsonException e)
            {
                error = $"Invalid JSON: {e.Message}";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error = $"Can't read the file: {e.Message}";
            }
            return null;
        }

        public static ConfigPreview Read(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return new ConfigPreview { Error = "Choose a config file" };
            string full = System.IO.Path.GetFullPath(path);
            if (!File.Exists(full))
                return new ConfigPreview { Path = full, Error = "The file doesn't exist" };
            JsonObject? document = ReadDocument(full, out string? error);
            if (document is null)
                return new ConfigPreview { Path = full, Error = error };
            if (document["ScriptModules"] is not JsonObject modules)
                return new ConfigPreview { Path = full, Error = "The file has no ScriptModules table" };
            ConfigPreview preview = new() { Path = full };
            JsonObject engine;
            if (document["EngineConfig"] is JsonObject table)
                engine = table;
            else
            {
                engine = document;
                preview.Warnings.Add("No EngineConfig table: xge reads the file flat (deprecated)");
            }
            preview.Renderer = Text(engine, "RendererModule");
            preview.Project = Text(engine, "ProjectPath");
            preview.Title = Text(engine, "WindowTitle");
            string bin = System.IO.Path.GetDirectoryName(Environment.ProcessPath) ?? Environment.CurrentDirectory;
            preview.AddModules(modules, 0, "default", bin);
            return preview;
        }

        private static string Text(JsonObject table, string key)
        {
            foreach (KeyValuePair<string, JsonNode?> pair in table)
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase) && pair.Value is JsonValue value && value.TryGetValue(out string? text))
                    return text ?? string.Empty;
            return string.Empty;
        }

        private void AddModules(JsonObject modules, int depth, string parentGroup, string bin)
        {
            foreach (KeyValuePair<string, JsonNode?> pair in modules)
            {
                string path = string.Empty;
                string group = parentGroup;
                bool paused = false;
                JsonObject? children = null;
                switch (pair.Value)
                {
                    case JsonValue value when value.TryGetValue(out string? text):
                        path = text ?? string.Empty;
                        break;
                    case JsonObject entry:
                        path = Text(entry, "path");
                        if (Text(entry, "group") is { Length: > 0 } g)
                            group = g;
                        paused = entry["paused"] is JsonValue p && p.TryGetValue(out bool b) && b;
                        children = entry["children"] as JsonObject;
                        break;
                }
                bool missing = path.Length > 0 && !File.Exists(System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(bin, path));
                if (missing)
                    Warnings.Add($"{pair.Key}: {path} isn't next to xge.exe");
                Modules.Add(new ConfigModule(pair.Key, path, group, paused, depth, missing));
                if (children is not null)
                    AddModules(children, depth + 1, group, bin);
            }
        }
    }

    // Run Config: picks a gameconfig file (recent configs or Browse), shows its module tree and runs xge.exe --config
    // with it. Renderer and project overrides go through a copy in %USERPROFILE%/ExtremeFocusGames/XGE/run/, because a
    // relative ProjectPath resolves against the config's own folder.
    public sealed class RunConfigDialog
    {
        public const string PopupId = "hub_runconfig";
        private const float Width = 600.0f;
        private const float TreeRow = 20.0f;

        private readonly object _lock = new();
        private readonly List<string> _files = new();
        private readonly List<string> _fileLabels = new();
        // The choices of the Renderer field and their module names; the first keeps the file's.
        private readonly List<string> _rendererLabels = new();
        private readonly List<string> _rendererModules = new();
        private readonly List<string> _projectLabels = new();
        private readonly List<string> _projectPaths = new();
        private string? _browsed;
        private int _file;
        private int _renderer;
        private int _project;
        private bool _console;
        private bool _noSplash;
        private bool _open;
        private ConfigPreview _preview = new();

        public static string RunDirectory => System.IO.Path.Combine(HubRecents.Directory, "run");

        // Launches xge with these arguments; returns false when it couldn't start.
        public Func<string, string, string, bool, bool>? Launch { get; set; }

        public void Open(string? path = null)
        {
            _files.Clear();
            foreach (HubConfigEntry entry in HubRecents.ReadConfigs())
                _files.Add(entry.Path);
            if (path is { Length: > 0 })
            {
                string full = System.IO.Path.GetFullPath(path);
                _files.RemoveAll(f => HubRecents.SamePath(f, full));
                _files.Insert(0, full);
            }
            _file = 0;
            _renderer = 0;
            _project = 0;
            _console = false;
            _noSplash = false;
            _rendererLabels.Clear();
            _rendererModules.Clear();
            _rendererLabels.Add("From file");
            _rendererModules.Add(string.Empty);
            foreach (string module in RendererModules.Installed())
            {
                _rendererLabels.Add(RendererModules.Label(module));
                _rendererModules.Add(module);
            }
            _projectLabels.Clear();
            _projectPaths.Clear();
            _projectLabels.Add("From file");
            _projectPaths.Add(string.Empty);
            _projectLabels.Add("None (empty tree)");
            _projectPaths.Add(string.Empty);
            foreach (HubProjectEntry project in HubStore.Data.Projects)
            {
                _projectLabels.Add(System.IO.Path.GetFileName(project.Path.TrimEnd('/', '\\')));
                _projectPaths.Add(project.Path);
            }
            Reload();
            _open = true;
        }

        private void Reload()
        {
            _fileLabels.Clear();
            foreach (string file in _files)
                _fileLabels.Add($"{System.IO.Path.GetFileName(file)}  ({System.IO.Path.GetDirectoryName(file)})");
            _fileLabels.Add("Browse...");
            _preview = _file < _files.Count ? ConfigPreview.Read(_files[_file]) : new ConfigPreview { Error = "Choose a config file" };
        }

        public void OnGUI()
        {
            if (_open)
            {
                _open = false;
                Gui.OpenPopup(PopupId);
            }
            using ModalScope modal = Gui.Modal(PopupId, "Run Config", new Vector2(Width, 0.0f));
            if (!modal.IsOpen)
                return;
            lock (_lock)
            {
                if (_browsed is string browsed)
                {
                    _browsed = null;
                    _files.RemoveAll(f => HubRecents.SamePath(f, browsed));
                    _files.Insert(0, System.IO.Path.GetFullPath(browsed));
                    _file = 0;
                    Reload();
                }
            }
            int file = _file;
            if (Gui.Combo("Config file", ref file, _fileLabels))
            {
                if (file == _files.Count)
                    Browse();
                else
                {
                    _file = file;
                    Reload();
                }
            }
            Gui.Combo("Renderer", ref _renderer, _rendererLabels);
            Gui.Combo("Project", ref _project, _projectLabels);
            Gui.Checkbox("Open with console", ref _console);
            Gui.Checkbox("No splash", ref _noSplash);
            DrawPreview();
            string? error = _preview.Error;
            string command = error is null ? $"xge.exe {Arguments(NeedsCopy() ? System.IO.Path.Combine(RunDirectory, "<copy>.json") : _preview.Path)}" : string.Empty;
            if (command.Length > 0)
                using (Gui.Font(FontStyle.Mono))
                    Gui.Label(command);
            if (error is not null)
                Message(error, StyleColor.IconMaterial);
            else if (_preview.Warnings.Count > 0)
                Message(_preview.Warnings[0] + (_preview.Warnings.Count > 1 ? $" (+{_preview.Warnings.Count - 1} more)" : string.Empty), StyleColor.IconWarning);
            using (Gui.Horizontal())
            {
                if (Gui.Button("Browse..."))
                    Browse();
                Gui.FlexibleSpace();
                using (Gui.Disabled(error is not null))
                {
                    if (Gui.Button("Run") && error is null && Run())
                        Gui.CloseModal();
                }
                if (Gui.Button("Cancel"))
                    Gui.CloseModal();
            }
        }

        private void Browse()
        {
            string? current = _file < _files.Count ? System.IO.Path.GetDirectoryName(_files[_file]) : null;
            FileDialog.OpenFile(path =>
            {
                if (path is null)
                    return;
                lock (_lock)
                    _browsed = path;
            }, "Game configs", "json;config", ExistingFolder(current ?? HubRecents.ConfigsDirectory));
        }

        private static string ExistingFolder(string? folder)
        {
            for (string? dir = folder; !string.IsNullOrEmpty(dir); dir = System.IO.Path.GetDirectoryName(dir))
                if (System.IO.Directory.Exists(dir))
                    return dir;
            return AppContext.BaseDirectory;
        }

        private static void Message(string text, StyleColor color)
        {
            using CanvasScope line = Gui.Canvas("##runconfig_message", new Vector2(0.0f, 18.0f));
            line.Draw.Text(new Vector2(0.0f, 2.0f), Style.Color(color), text);
        }

        private void DrawPreview()
        {
            float height = MathF.Min(MathF.Max(_preview.Modules.Count + 1, 3) * TreeRow + 8.0f, 220.0f);
            using (Gui.ScrollArea("##runconfig_tree", new Vector2(0.0f, height), ScrollAreaFlags.Padded))
            {
                using (CanvasScope rootRow = Gui.Canvas("##runconfig_root", new Vector2(0.0f, TreeRow)))
                {
                    rootRow.Draw.Icon(Icon.Globe, new Vector2(9.0f, TreeRow * 0.5f), 13.0f, Style.Color(StyleColor.Accent));
                    using (Gui.Font(FontStyle.Bold))
                        rootRow.Draw.Text(new Vector2(20.0f, 2.0f), Style.Color(StyleColor.Text), "root");
                    string summary = SummaryText();
                    rootRow.Draw.Text(new Vector2(rootRow.Size.x - Gui.MeasureText(summary).x - 4.0f, 2.0f), Style.Color(StyleColor.TextDim), summary);
                }
                for (int i = 0; i < _preview.Modules.Count; i++)
                {
                    ConfigModule module = _preview.Modules[i];
                    using CanvasScope row = Gui.Canvas($"##runconfig_row{i}", new Vector2(0.0f, TreeRow));
                    Painter draw = row.Draw;
                    float indent = 14.0f * (module.Depth + 1);
                    float cy = MathF.Floor(TreeRow * 0.5f) + 0.5f;
                    Color32 line = new(255, 255, 255, 40);
                    draw.Line(new Vector2(indent - 6.5f, 0.0f), new Vector2(indent - 6.5f, IsLastSibling(i) ? cy : TreeRow), line);
                    draw.Line(new Vector2(indent - 6.5f, cy), new Vector2(indent + 1.0f, cy), line);
                    for (int level = 0; level < module.Depth; level++)
                        if (LevelContinues(i, level))
                            draw.Line(new Vector2(14.0f * (level + 1) - 6.5f, 0.0f), new Vector2(14.0f * (level + 1) - 6.5f, TreeRow), line);
                    Icon icon = module.IsNull ? Icon.Group : module.IsCoreCLR ? Icon.CSharpFile : Icon.Code;
                    draw.Icon(icon, new Vector2(indent + 9.0f, TreeRow * 0.5f), 13.0f, module.IsCoreCLR ? Style.Color(StyleColor.IconData) : Style.Color(StyleColor.Icon));
                    Color32 name = module.Missing ? Style.Color(StyleColor.IconWarning) : Style.Color(StyleColor.Text);
                    draw.Text(new Vector2(indent + 20.0f, 2.0f), name, module.Paused ? $"{module.Id} (paused)" : module.Id);
                    string chip = module.Host;
                    float chipWidth = Gui.MeasureText(chip).x + 10.0f;
                    float x = row.Size.x - chipWidth - 4.0f;
                    draw.RectFilled(Rect.FromXYWH(x, 3.0f, chipWidth, TreeRow - 6.0f), new Color32(255, 255, 255, 18), 3.0f);
                    draw.Text(new Vector2(x + 5.0f, 2.0f), Style.Color(StyleColor.TextDim), chip);
                    if (module.Path.Length > 0)
                    {
                        using (Gui.Font(FontStyle.Mono))
                        {
                            float pathX = x - Gui.MeasureText(module.Path).x - 8.0f;
                            if (pathX > indent + 30.0f + Gui.MeasureText(module.Id).x)
                                draw.Text(new Vector2(pathX, 2.0f), Style.Color(StyleColor.TextDim), module.Path);
                        }
                    }
                }
            }
        }

        private bool IsLastSibling(int index)
        {
            int depth = _preview.Modules[index].Depth;
            for (int i = index + 1; i < _preview.Modules.Count; i++)
            {
                if (_preview.Modules[i].Depth < depth)
                    return true;
                if (_preview.Modules[i].Depth == depth)
                    return false;
            }
            return true;
        }

        private bool LevelContinues(int index, int level)
        {
            for (int i = index + 1; i < _preview.Modules.Count; i++)
            {
                int depth = _preview.Modules[i].Depth;
                if (depth < level)
                    return false;
                if (depth == level)
                    return true;
            }
            return false;
        }

        private string SummaryText()
        {
            string renderer = _renderer == 0 ? _preview.Renderer : _rendererModules[_renderer];
            string project = _project switch { 0 => _preview.Project, 1 => string.Empty, _ => _projectPaths[_project] };
            return $"{(renderer.Length > 0 ? renderer : "no renderer")}  |  {(project.Length > 0 ? System.IO.Path.GetFileName(project.TrimEnd('/', '\\')) : "no project")}";
        }

        private bool NeedsCopy() => _renderer != 0 || _project != 0;

        private string Arguments(string configPath) => $"--config \"{configPath}\"{(_noSplash ? " --no-splash" : string.Empty)}";

        // Runs a file as it is (no overrides), without showing the dialog.
        public bool RunFile(string path)
        {
            Open(path);
            _open = false;
            return _preview.Error is null && Run();
        }

        public bool Run()
        {
            string config = _preview.Path;
            if (NeedsCopy())
            {
                string? copy = WriteCopy();
                if (copy is null)
                    return false;
                config = copy;
            }
            HubRecents.TouchConfig(_preview.Path);
            Debug.Log($"[Hub] Run config {_preview.Path}{(config != _preview.Path ? $" through {config}" : string.Empty)}");
            return Launch?.Invoke(Arguments(config), System.IO.Path.GetFileNameWithoutExtension(_preview.Path), _preview.Path, _console) ?? false;
        }

        private string? WriteCopy()
        {
            JsonObject? document = ConfigPreview.ReadDocument(_preview.Path, out string? error);
            if (document is null)
            {
                Debug.LogError($"[Hub] {error}");
                return null;
            }
            if (document["EngineConfig"] is not JsonObject engine)
            {
                engine = new JsonObject();
                foreach (KeyValuePair<string, JsonNode?> pair in document.ToList())
                {
                    if (pair.Key == "ScriptModules")
                        continue;
                    document.Remove(pair.Key);
                    engine[pair.Key] = pair.Value;
                }
                document["EngineConfig"] = engine;
            }
            string folder = System.IO.Path.GetDirectoryName(_preview.Path)!;
            if (_renderer != 0)
                engine["RendererModule"] = _rendererModules[_renderer];
            if (_project == 1)
                engine.Remove("ProjectPath");
            else if (_project > 1)
                engine["ProjectPath"] = _projectPaths[_project];
            else if (_preview.Project.Length > 0 && !System.IO.Path.IsPathRooted(_preview.Project))
                engine["ProjectPath"] = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, _preview.Project));
            try
            {
                Directory.CreateDirectory(RunDirectory);
                string copy = System.IO.Path.Combine(RunDirectory, $"{System.IO.Path.GetFileNameWithoutExtension(_preview.Path)}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                File.WriteAllText(copy, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 2, NewLine = "\r\n" }) + "\r\n");
                return copy;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Hub] Can't write the run copy: {e.Message}");
                return null;
            }
        }
    }
}
