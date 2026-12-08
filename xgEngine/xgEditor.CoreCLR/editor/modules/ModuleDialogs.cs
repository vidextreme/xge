// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Shared parts of the Modules panel's dialogs: the attach-under list, labelled fields, the inline error and the
    // Cancel / commit buttons (Escape / Enter).
    internal static class ModuleDialogUI
    {
        public const float ButtonWidth = 80.0f;

        public static string XGEFolder => Path.GetDirectoryName(Environment.ProcessPath) ?? Environment.CurrentDirectory;

        public static List<string> RunningNodes(ModulesPanel panel) =>
            panel.Snapshot.Where(s => s.IsRunning).Select(s => s.Id).ToList();

        public static bool Field(string label, string id, TextBuffer buffer, string hint, bool focus = false)
        {
            Gui.Label(label);
            if (focus)
                Gui.FocusNext();
            return (Gui.TextField(id, buffer, hint, 0.0f, focus ? TextFieldFlags.SetText : TextFieldFlags.None) & Result.Changed) != 0;
        }

        public static void Message(string? text, bool warning)
        {
            if (text is null)
                return;
            using var line = Gui.Canvas("##dialog_message", new Vector2(0.0f, 18.0f));
            Color32 color = warning ? Style.Color(StyleColor.IconWarning) : ModulesPanel.FailedColor;
            line.Draw.Icon(warning ? Icon.Warning : Icon.Error, new Vector2(7.0f, 9.0f), 12.0f, color);
            line.Draw.Text(new Vector2(18.0f, 2.0f), color, text);
        }

        // Returns +1 to commit, -1 to cancel, 0 otherwise.
        public static int Buttons(string commitLabel, string? error)
        {
            Gui.Space(4.0f);
            bool commit = Gui.KeyPressed(Key.Enter, false) && error is null;
            bool cancel = Gui.KeyPressed(Key.Escape, false);
            float width = MathF.Max(Gui.AvailableSize.x, ButtonWidth * 2.0f + 4.0f);
            using (var buttons = Gui.Canvas("##dialog_buttons", new Vector2(width, 22.0f)))
            {
                cancel |= ToggleButton.Draw(buttons.Draw, "##dialog_cancel", Rect.FromXYWH(width - ButtonWidth * 2.0f - 4.0f, 0.0f, ButtonWidth, 22.0f), Icon.None, null,
                    "Cancel", null, null, false, true, ToggleDot.None).Clicked();
                commit |= ToggleButton.Draw(buttons.Draw, "##dialog_commit", Rect.FromXYWH(width - ButtonWidth, 0.0f, ButtonWidth, 22.0f), Icon.None, null,
                    commitLabel, null, error, error is null, error is null, ToggleDot.None).Clicked();
            }
            return cancel ? -1 : commit ? 1 : 0;
        }

        public static string? CheckId(ModulesPanel panel, string id)
        {
            if (id.Length == 0)
                return "Enter an id";
            if (id.Any(char.IsWhiteSpace))
                return "Ids have no spaces";
            if (panel.Snapshot.Any(s => string.Equals(s.Id, id, StringComparison.Ordinal)))
                return $"A node named {id} is already in the tree";
            return null;
        }
    }

    // Run Module: loads a module file (Native or CoreCLR DLL) under a running node. The host follows the file the way the
    // engine picks it (".CoreCLR." in the name = CoreCLR, otherwise native); the id defaults to the file name.
    internal sealed class RunModuleDialog
    {
        private const string PopupId = "Run Module##modules_run";

        private readonly TextBuffer _path = new(1024);
        private readonly TextBuffer _id = new(128);
        private readonly TextBuffer _group = new(128);
        private readonly object _lock = new();
        private List<string> _parents = new();
        private string _pendingParent = string.Empty;
        private string? _browsed;
        private int _parent;
        private bool _open;
        private bool _focus;
        private bool _idEdited;

        public void Open(string parent)
        {
            _pendingParent = parent;
            _path.Text = string.Empty;
            _id.Text = string.Empty;
            _group.Text = string.Empty;
            _idEdited = false;
            _open = true;
        }

        public static string ResolvePath(string path)
        {
            path = path.Trim().Trim('"');
            if (path.Length == 0)
                return path;
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(ModuleDialogUI.XGEFolder, path));
        }

        public static string DefaultId(string path) => Path.GetFileNameWithoutExtension(path).Replace(' ', '.').ToLowerInvariant();

        public static bool IsCoreCLR(string path) => Path.GetFileName(path).Contains(".CoreCLR.", StringComparison.Ordinal);

        // Paths under xge.exe's folder are kept relative to it (like gameconfig), so a saved config stays portable.
        public static void Commit(string id, string fullPath, string parent, string? group)
        {
            string relative = Path.GetRelativePath(ModuleDialogUI.XGEFolder, fullPath);
            string path = relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? fullPath : relative;
            ModulesPanel.NoteAdded(id, parent);
            ScriptRuntime.RunBetweenFrames(() =>
            {
                bool ok = ScriptRuntime.AddScriptModule(id, path, parent, string.IsNullOrEmpty(group) ? null : group);
                if (ok)
                    Debug.Log($"[Modules] Ran {id} under {parent} ({path})");
                else
                    Debug.LogWarning($"[Modules] Couldn't run {id} under {parent} ({path}); the tree shows it as failed");
            });
        }

        private string? Validate(ModulesPanel panel, out string? warning)
        {
            warning = null;
            string full = ResolvePath(_path.Text);
            if (full.Length == 0)
                return "Choose a module file";
            if (!File.Exists(full))
                return "The file doesn't exist";
            string extension = Path.GetExtension(full).ToLowerInvariant();
            if (extension is not (".dll" or ".so" or ".dylib"))
                return "Module files are .dll files";
            if (IsCoreCLR(full) && !File.Exists(Path.ChangeExtension(full, ".runtimeconfig.json")))
                return $"{Path.GetFileNameWithoutExtension(full)}.runtimeconfig.json must be next to the DLL";
            if (_parents.Count == 0)
                return "No running node to attach under";
            if (ModuleDialogUI.CheckId(panel, _id.Text.Trim()) is string error)
                return error;
            if (!full.StartsWith(ModuleDialogUI.XGEFolder, StringComparison.OrdinalIgnoreCase))
                warning = "The file is outside xge's folder: a saved config keeps its absolute path";
            return null;
        }

        public void OnGUI(ModulesPanel panel)
        {
            if (_open)
            {
                _open = false;
                _parents = ModuleDialogUI.RunningNodes(panel);
                _parent = Math.Max(0, _parents.IndexOf(_pendingParent));
                _focus = true;
                Gui.OpenPopup(PopupId);
            }
            using var modal = Gui.Modal(PopupId, "Run Module", new Vector2(460.0f, 0.0f));
            if (!modal.IsOpen)
                return;
            lock (_lock)
            {
                if (_browsed is string browsed)
                {
                    _browsed = null;
                    _path.Text = browsed;
                    if (!_idEdited)
                        _id.Text = DefaultId(browsed);
                }
            }
            Gui.Combo("Attach under", ref _parent, _parents);
            Gui.Label("Module file");
            using (Gui.Horizontal(4.0f))
            {
                if (_focus)
                    Gui.FocusNext();
                if ((Gui.TextField("##run_path", _path, "Path to a .dll (relative to xge.exe's folder)", 0.0f, _focus ? TextFieldFlags.SetText : TextFieldFlags.None) & Result.Changed) != 0
                    && !_idEdited)
                    _id.Text = DefaultId(_path.Text.Trim().Trim('"'));
                _focus = false;
                if (Gui.Button("Browse..."))
                    FileDialog.OpenFile(path =>
                    {
                        if (path is null)
                            return;
                        lock (_lock)
                            _browsed = path;
                    }, "Script modules", "dll", ModuleDialogUI.XGEFolder);
            }
            string full = ResolvePath(_path.Text);
            Gui.PropertyLabel("Host", full.Length == 0 ? "-" : IsCoreCLR(full) ? "CoreCLR (from the file name)" : "Native (from the file name)");
            if (ModuleDialogUI.Field("Id", "##run_id", _id, "Node id"))
                _idEdited = true;
            string parentGroup = _parents.Count > 0 ? panel.Snapshot.FirstOrDefault(s => s.Id == _parents[_parent])?.Group ?? string.Empty : string.Empty;
            ModuleDialogUI.Field("Group", "##run_group", _group, $"Inherit ({parentGroup})");
            string? error = Validate(panel, out string? warning);
            ModuleDialogUI.Message(error ?? warning, error is null);
            int answer = ModuleDialogUI.Buttons("Run", error);
            if (answer < 0)
                Gui.ClosePopup();
            else if (answer > 0)
            {
                Commit(_id.Text.Trim(), full, _parents[_parent], _group.Text.Trim());
                Gui.ClosePopup();
            }
        }
    }

    // Null Node: a node without code under a running node. It groups modules, gives them an attach point and pauses them
    // together.
    internal sealed class NullNodeDialog
    {
        private const string PopupId = "Add Null Node##modules_null";

        private readonly TextBuffer _id = new(128);
        private readonly TextBuffer _group = new(128);
        private List<string> _parents = new();
        private string _pendingParent = string.Empty;
        private int _parent;
        private bool _open;
        private bool _focus;

        public void Open(string parent)
        {
            _pendingParent = parent;
            _id.Text = string.Empty;
            _group.Text = string.Empty;
            _open = true;
        }

        public static void Commit(string id, string parent, string? group)
        {
            ModulesPanel.NoteAdded(id, parent);
            ScriptRuntime.RunBetweenFrames(() =>
            {
                bool ok = ScriptModules.AddNullNode(id, parent, string.IsNullOrEmpty(group) ? null : group);
                if (ok)
                    Debug.Log($"[Modules] Added null node {id} under {parent}");
                else
                    Debug.LogWarning($"[Modules] Couldn't add null node {id} under {parent}");
            });
        }

        public void OnGUI(ModulesPanel panel)
        {
            if (_open)
            {
                _open = false;
                _parents = ModuleDialogUI.RunningNodes(panel);
                _parent = Math.Max(0, _parents.IndexOf(_pendingParent));
                _focus = true;
                Gui.OpenPopup(PopupId);
            }
            using var modal = Gui.Modal(PopupId, "Add Null Node", new Vector2(380.0f, 0.0f));
            if (!modal.IsOpen)
                return;
            Gui.Combo("Attach under", ref _parent, _parents);
            ModuleDialogUI.Field("Id", "##null_id", _id, "Node id", _focus);
            _focus = false;
            string parentGroup = _parents.Count > 0 ? panel.Snapshot.FirstOrDefault(s => s.Id == _parents[_parent])?.Group ?? string.Empty : string.Empty;
            ModuleDialogUI.Field("Group", "##null_group", _group, $"Inherit ({parentGroup})");
            string? error = _parents.Count == 0 ? "No running node to attach under" : ModuleDialogUI.CheckId(panel, _id.Text.Trim());
            ModuleDialogUI.Message(error, false);
            int answer = ModuleDialogUI.Buttons("Add", error);
            if (answer < 0)
                Gui.ClosePopup();
            else if (answer > 0)
            {
                Commit(_id.Text.Trim(), _parents[_parent], _group.Text.Trim());
                Gui.ClosePopup();
            }
        }
    }
}
