// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Save Config: writes the running tree as a gameconfig file outside the project (xge.exe --config <file> runs it).
    // EngineConfig comes from the config xge loaded; ScriptModules is the compact form of the tree under root: a string
    // for a plain path node, an object for null nodes ({} when empty) and for nodes with a group that differs from
    // their parent's, a paused state or children. Function modules (game.project) are left out: the editor loads the
    // project from ProjectPath.
    internal sealed class SaveConfigDialog
    {
        private const string PopupId = "Save Config##modules_save";
        private static readonly string[] _projectChoices = { "Absolute path", "None (empty tree)" };
        private static readonly string[] _reservedNames = { "gameconfig.json", "hub.config", "emptytree.config" };

        private readonly TextBuffer _name = new(128);
        private readonly TextBuffer _folder = new(1024);
        private readonly object _lock = new();
        private string? _browsed;
        private int _project;
        private bool _renderer = true;
        private bool _hub = true;
        private bool _open;
        private bool _focus;
        private string _preview = string.Empty;
        private long _previewAt = long.MinValue;

        public void Open(string? path = null)
        {
            if (path is { Length: > 0 })
            {
                string full = Path.GetFullPath(path);
                _name.Text = Path.GetFileNameWithoutExtension(full);
                _folder.Text = Path.GetDirectoryName(full) ?? HubRecents.ConfigsDirectory;
            }
            else
            {
                _name.Text = ProjectService.Current is ProjectInfo project ? $"{project.Name}-tree" : "tree";
                _folder.Text = HubRecents.ConfigsDirectory;
            }
            _project = ProjectService.Current is null ? 1 : 0;
            _previewAt = long.MinValue;
            _open = true;
        }

        public static string TargetPath(string folder, string name)
        {
            name = name.Trim();
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".config", StringComparison.OrdinalIgnoreCase))
                name += ".json";
            return Path.GetFullPath(Path.Combine(folder.Trim().Trim('"'), name));
        }

        public static string? Check(string folder, string name)
        {
            name = name.Trim();
            if (name.Length == 0)
                return "Enter a name";
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return "The name has characters a file name can't have";
            if (folder.Trim().Length == 0)
                return "Choose a folder";
            string path;
            try
            {
                path = TargetPath(folder, name);
            }
            catch (Exception)
            {
                return "The folder isn't a valid path";
            }
            if (ProjectService.Current is ProjectInfo project && IsInside(path, project.Root))
                return "Choose a folder outside the project";
            string bin = Path.GetFullPath(ModuleDialogUI.XGEFolder);
            if (string.Equals(Path.GetDirectoryName(path), bin.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                && _reservedNames.Any(n => string.Equals(n, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)))
                return $"{Path.GetFileName(path)} ships with xge: choose another name";
            return null;
        }

        private static bool IsInside(string path, string folder)
        {
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        public static string BuildText(IReadOnlyList<ScriptModuleInfo> snapshot, bool projectAbsolute, bool includeRenderer)
        {
            JsonObject engine = ReadEngineConfig();
            engine.Remove("ProjectPath");
            engine.Remove("ConfigPath");
            if (projectAbsolute && ProjectService.Current is ProjectInfo project)
                engine["ProjectPath"] = project.Root;
            if (!includeRenderer)
            {
                engine.Remove("RendererModule");
                engine.Remove("WindowWidth");
                engine.Remove("WindowHeight");
            }
            JsonObject document = new()
            {
                ["EngineConfig"] = engine,
                ["ScriptModules"] = BuildModules(snapshot),
            };
            return document.ToJsonString(JSONFile.Options) + "\r\n";
        }

        private static JsonObject ReadEngineConfig()
        {
            string path = ScriptModules.ConfigPath;
            if (path.Length == 0 || !File.Exists(path))
                return new JsonObject();
            try
            {
                JsonNode? node = JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (node is not JsonObject document)
                    return new JsonObject();
                if (document["EngineConfig"] is JsonObject table)
                    return (JsonObject)table.DeepClone();
                JsonObject flat = new();
                foreach (KeyValuePair<string, JsonNode?> pair in document)
                    if (pair.Key != "ScriptModules")
                        flat[pair.Key] = pair.Value?.DeepClone();
                return flat;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Modules] Couldn't read {path} for its EngineConfig: {exception.Message}");
                return new JsonObject();
            }
        }

        public static JsonObject BuildModules(IReadOnlyList<ScriptModuleInfo> snapshot)
        {
            JsonObject modules = new();
            if (snapshot.Count == 0)
                return modules;
            Dictionary<string, List<ScriptModuleInfo>> children = new(StringComparer.Ordinal);
            foreach (ScriptModuleInfo info in snapshot.Skip(1))
            {
                if (!children.TryGetValue(info.ParentId, out List<ScriptModuleInfo>? list))
                    children[info.ParentId] = list = new List<ScriptModuleInfo>();
                list.Add(info);
            }
            ScriptModuleInfo root = snapshot[0];
            AddChildren(modules, root, children);
            return modules;
        }

        private static void AddChildren(JsonObject target, ScriptModuleInfo parent, Dictionary<string, List<ScriptModuleInfo>> children)
        {
            if (!children.TryGetValue(parent.Id, out List<ScriptModuleInfo>? list))
                return;
            foreach (ScriptModuleInfo child in list)
                if (child.Kind != ScriptModuleKind.External && child.Kind != ScriptModuleKind.Root)
                    target[child.Id] = Node(child, parent.Group, children);
        }

        private static JsonNode Node(ScriptModuleInfo info, string parentGroup, Dictionary<string, List<ScriptModuleInfo>> children)
        {
            JsonObject kids = new();
            AddChildren(kids, info, children);
            bool group = info.Group.Length > 0 && !string.Equals(info.Group, parentGroup, StringComparison.Ordinal);
            bool paused = info.Status == ScriptModuleStatus.Paused;
            bool editor = ModuleTabs.IsEditor(info.Id);
            if (info.Kind != ScriptModuleKind.Null && !group && !paused && !editor && kids.Count == 0)
                return JsonValue.Create(info.Path)!;
            JsonObject node = new();
            if (info.Kind != ScriptModuleKind.Null)
                node["path"] = info.Path;
            if (group)
                node["group"] = info.Group;
            if (paused)
                node["paused"] = true;
            if (editor)
                node[ModuleTabs.Key] = ModuleTabs.EditorValue;
            if (kids.Count > 0)
                node["children"] = kids;
            return node;
        }

        public static bool Save(string path, string text, bool addToHub)
        {
            try
            {
                JSONFile.WriteText(path, text);
            }
            catch (Exception exception)
            {
                Debug.LogError($"[Modules] Couldn't save config {path}: {exception.Message}");
                return false;
            }
            if (addToHub)
                HubRecents.TouchConfig(path);
            Debug.Log($"[Modules] Saved config {path}");
            return true;
        }

        public static void SaveHook(string path)
        {
            string full = Path.GetFullPath(path);
            if (Check(Path.GetDirectoryName(full) ?? string.Empty, Path.GetFileName(full)) is string error)
            {
                Debug.LogWarning($"[Modules] Save config refused {full}: {error}");
                return;
            }
            Save(full, BuildText(ScriptModules.Snapshot(), ProjectService.Current is not null, true), false);
        }

        public void OnGUI(ModulesPanel panel)
        {
            if (_open)
            {
                _open = false;
                _focus = true;
                Gui.OpenPopup(PopupId);
            }
            using var modal = Gui.Modal(PopupId, "Save Config", new Vector2(560.0f, 0.0f));
            if (!modal.IsOpen)
                return;
            lock (_lock)
            {
                if (_browsed is string browsed)
                {
                    _browsed = null;
                    _folder.Text = browsed;
                }
            }
            ModuleDialogUI.Field("Name", "##save_name", _name, "File name (.json is added)", _focus);
            _focus = false;
            Gui.Label("Folder");
            using (Gui.Horizontal(4.0f))
            {
                Gui.TextField("##save_folder", _folder, "Folder outside the project", 0.0f, TextFieldFlags.None);
                if (Gui.Button("Browse..."))
                    FileDialog.OpenFolder(path =>
                    {
                        if (path is null)
                            return;
                        lock (_lock)
                            _browsed = path;
                    }, Directory.Exists(_folder.Text) ? _folder.Text : HubRecents.ConfigsDirectory);
            }
            using (Gui.Disabled(ProjectService.Current is null))
            {
                if (Gui.Combo("Project", ref _project, _projectChoices))
                    _previewAt = long.MinValue;
            }
            if (Gui.Checkbox("Renderer and window size", ref _renderer))
                _previewAt = long.MinValue;
            Gui.Checkbox("Add to the Hub's recent configs", ref _hub);
            string? error = Check(_folder.Text, _name.Text);
            string? warning = null;
            string path = string.Empty;
            if (error is null)
            {
                path = TargetPath(_folder.Text, _name.Text);
                if (File.Exists(path))
                    warning = "A file with this name exists: Save replaces it";
            }
            if (_previewAt == long.MinValue || Environment.TickCount64 - _previewAt > 500)
            {
                _previewAt = Environment.TickCount64;
                _preview = BuildText(panel.Snapshot, _project == 0 && ProjectService.Current is not null, _renderer);
            }
            if (path.Length > 0)
                using (Gui.Font(FontStyle.Mono))
                    Gui.Label(path);
            Gui.TextArea("##save_preview", _preview, new Vector2(0.0f, 200.0f));
            ModuleDialogUI.Message(error ?? warning, error is null);
            int answer = ModuleDialogUI.Buttons(warning is null ? "Save" : "Replace", error);
            if (answer < 0)
                Gui.ClosePopup();
            else if (answer > 0 && Save(path, BuildText(panel.Snapshot, _project == 0 && ProjectService.Current is not null, _renderer), _hub))
                Gui.ClosePopup();
        }
    }
}
