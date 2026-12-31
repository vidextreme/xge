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
    // Remembers the editor's UI per user in UserSettings/EditorLayout.json (the project's, else
    // %USERPROFILE%/ExtremeFocusGames/XGE/UserSettings without a project): the main window (rect, maximized,
    // fullscreen), ImGui's docking and floating windows, which panel tools are open (extra instances too) and each
    // IPersistentPanel's state (folders, filters, the Scene view's eye...). Load runs in Init before the first frame;
    // changes are saved 1 s after they settle, and on shutdown. Test runs (any other XG_*TEST* variable) neither load
    // nor save, so they stay deterministic and never overwrite a user's layout.
    public static class EditorLayout
    {
        public const string FileName = "EditorLayout.json";
        private const long CheckMilliseconds = 500;
        private const long SettleMilliseconds = 1000;

        private static string? _path;
        private static EditorLayoutFile? _loaded;
        private static bool _enabled;
        private static bool _panelsApplied;
        private static string _imguiText = string.Empty;
        private static MainWindow.State? _restored;
        private static string _written = string.Empty;
        private static readonly List<EditorLayoutFile.PanelEntry> _late = new();
        private static int _lateVersion;
        private static string _pending = string.Empty;
        private static long _pendingSince;
        private static long _nextCheck;
        private static long _frames;

        public static string? Path => _path;

        public static string PathForProject(ProjectInfo? project) => project is not null
            ? System.IO.Path.Combine(project.Root, "UserSettings", FileName)
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ExtremeFocusGames", "XGE", "UserSettings", FileName);

        private static bool IsTestRun() =>
            Environment.GetEnvironmentVariables().Keys.OfType<string>().Any(k =>
                k.StartsWith("XG_", StringComparison.Ordinal) && k.Contains("TEST", StringComparison.Ordinal) && k != "XG_UI_TEST_LAYOUT");

        // Reads the file and applies the window and ImGui's layout. Panel states follow in ApplyPanels / the first Tick.
        public static void Load()
        {
            _path = PathForProject(ProjectService.Current);
            _enabled = !IsTestRun();
            if (!_enabled || !File.Exists(_path))
                return;
            try
            {
                _written = File.ReadAllText(_path);
                _loaded = EditorLayoutFile.Parse(_written);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Layout] Could not read {_path}: {e.Message}");
                return;
            }
            if (_loaded.Window is EditorLayoutFile.WindowState window && window.Width > 0 && window.Height > 0)
            {
                List<EditorLayoutFile.Area> areas = MainWindow.Displays.Select(d => new EditorLayoutFile.Area(d.WorkX, d.WorkY, d.WorkWidth, d.WorkHeight)).ToList();
                EditorLayoutFile.WindowState placed = EditorLayoutFile.Clamp(window, areas);
                MainWindow.Set(new MainWindow.State(placed.X, placed.Y, placed.Width, placed.Height, placed.Maximized, placed.Fullscreen));
                _restored = new MainWindow.State(placed.X, placed.Y, placed.Width, placed.Height, false, false);
            }
            if (_loaded.ImGuiText.Length > 0)
            {
                ImUI.SetLayoutText(_loaded.ImGuiText);
                _imguiText = _loaded.ImGuiText;
            }
            Debug.Log($"[Layout] Loaded {_path} ({_loaded.Panels.Count} panel(s))");
        }

        // Hands each registered panel its saved open state and contents. Init applies it before the first frame, when Tools
        // doesn't know the panel types yet (the engine initializes it after Init), so only the first Tick opens missing
        // panels. Extra instances of a unique panel are dropped.
        public static void ApplyPanels(bool openMissing)
        {
            if (_loaded is not null && ToolsOrNull() is { } tools)
                ApplyPanels(tools, _loaded.Panels, openMissing);
        }

        private static void ApplyPanels(Tools tools, IEnumerable<EditorLayoutFile.PanelEntry> panels, bool openMissing)
        {
            foreach (EditorLayoutFile.PanelEntry entry in panels)
            {
                Type? type = FindType(tools, entry.Type);
                if (type is null || (entry.Instance > 0 && IsUnique(type)))
                    continue;
                Panel? panel = InstanceOf(type, entry.Instance);
                if (panel is null && entry.Open && openMissing && typeof(IPanelTool).IsAssignableFrom(type))
                    for (int guard = 0; guard < 8 && panel is null; guard++)
                    {
                        if (tools.OpenPanel(type) is null)
                            break;
                        tools.Tick();
                        panel = InstanceOf(type, entry.Instance);
                    }
                if (panel is null)
                    continue;
                if (entry.Open && !panel.IsOpen)
                    panel.Open();
                else if (!entry.Open && panel.IsOpen)
                    panel.Close();
                if (panel is IPersistentPanel persistent && entry.State is not null)
                {
                    try
                    {
                        persistent.LoadState(entry.State);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning($"[Layout] {entry.Type} could not restore its state: {e.Message}");
                    }
                }
            }
        }

        // The default arrangement: reopens the panels a new project starts with and rebuilds the docking. Other open panels
        // stay open, back in their default place.
        public static void Reset()
        {
            Panel.Open<ScenePanel>();
            Panel.Open<GamePanel>();
            Panel.Open<HierarchyPanel>();
            Panel.Open<InspectorPanel>();
            Panel.Open<ConsolePanel>();
            Panel.Open<NavigatorPanel>();
            Panel.Open<ToolsPanel>();
            ImUI.ResetLayout();
        }

        public static void Tick()
        {
            _frames++;
            Test.Update(_frames);
            if (!_enabled)
                return;
            if (!_panelsApplied)
            {
                _panelsApplied = true;
                ApplyPanels(true);
                if (_loaded is not null && ToolsOrNull() is { } known)
                {
                    _late.AddRange(_loaded.Panels.Where(p => p.Open && FindType(known, p.Type) is null));
                    _lateVersion = known.Version;
                }
                _loaded = null;
                return;
            }
            ApplyLate();
            long now = Environment.TickCount64;
            if (now < _nextCheck)
                return;
            _nextCheck = now + CheckMilliseconds;
            string json = Capture().ToJSON();
            if (json == _written)
            {
                _pending = string.Empty;
                return;
            }
            if (json != _pending)
            {
                _pending = json;
                _pendingSince = now;
                return;
            }
            if (now - _pendingSince >= SettleMilliseconds)
                Write(json);
        }

        // Open panels of the saved layout whose types appear after the first Tick (a kit's module starts later). They stay
        // in the file while the kit is off.
        private static void ApplyLate()
        {
            if (_late.Count == 0 || ToolsOrNull() is not { } tools || tools.Version == _lateVersion)
                return;
            _lateVersion = tools.Version;
            List<EditorLayoutFile.PanelEntry> found = _late.Where(p => FindType(tools, p.Type) is not null).ToList();
            if (found.Count == 0)
                return;
            _late.RemoveAll(found.Contains);
            ApplyPanels(tools, found, true);
            _lateVersion = tools.Version;
        }

        public static void Save()
        {
            if (_enabled && _panelsApplied && _path is not null)
                Write(Capture().ToJSON());
        }

        // The current UI as a layout file. Panels come from the kit, not from Tools: at shutdown the engine shuts the
        // subsystems down before this module, and Tools has already forgotten its panels.
        public static EditorLayoutFile Capture()
        {
            EditorLayoutFile layout = new();
            if (MainWindow.TryGet(out MainWindow.State state))
            {
                state = GameView.WindowBefore ?? state;
                if (!state.Maximized && !state.Fullscreen)
                    _restored = state;
                MainWindow.State rect = _restored ?? state;
                layout.Window = new EditorLayoutFile.WindowState(rect.X, rect.Y, rect.Width, rect.Height, state.Maximized, state.Fullscreen);
            }
            if (ImUI.IsLayoutDirty || _imguiText.Length == 0)
                _imguiText = ImUI.GetLayoutText();
            layout.ImGuiText = _imguiText;
            foreach (Panel panel in ImUI.RegisteredPanels)
            {
                IPanelTool? tool = panel as IPanelTool;
                if ((tool is null && panel is not IPersistentPanel) || !panel.IsRegistered)
                    continue;
                JsonObject? panelState = null;
                if (panel is IPersistentPanel persistent)
                {
                    try
                    {
                        panelState = persistent.SaveState();
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning($"[Layout] {panel.GetType().FullName} could not save its state: {e.Message}");
                    }
                }
                layout.Panels.Add(new EditorLayoutFile.PanelEntry
                {
                    Type = panel.GetType().FullName ?? panel.GetType().Name,
                    Instance = tool?.InstanceIndex ?? 0,
                    Open = panel.IsOpen,
                    State = panelState,
                });
            }
            layout.Panels.AddRange(_late);
            return layout;
        }

        private static void Write(string json)
        {
            if (_path is null)
                return;
            try
            {
                if (JSONFile.WriteText(_path, json))
                    Debug.Log($"[Layout] Saved {_path}");
                _written = json;
                _pending = string.Empty;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Layout] Could not write {_path}: {e.Message}");
            }
        }

        private static Tools? ToolsOrNull() => Subsystem.Get<Tools>();

        private static Type? FindType(Tools tools, string fullName) =>
            tools.PanelInstances.Select(p => p.GetType()).FirstOrDefault(t => t.FullName == fullName)
            ?? typeof(EditorLayout).Assembly.GetType(fullName)
            ?? ImUI.RegisteredPanels.Select(p => p.GetType()).FirstOrDefault(t => t.FullName == fullName);

        private static Panel? InstanceOf(Type type, int instance) =>
            ImUI.RegisteredPanels.FirstOrDefault(p => p.GetType() == type && ((p as IPanelTool)?.InstanceIndex ?? 0) == instance);

        private static bool IsUnique(Type type) =>
            type.GetCustomAttributes(typeof(PanelToolAttribute), false).OfType<PanelToolAttribute>().Any(a => a.Unique);

        // XG_UI_TEST_LAYOUT=move=<x>,<y>,<w>,<h>|maximize|fullscreen|open=<panel type>|editmaterial=<.xcm>|editmodel=<.fbx>|navfolder=<folder>|eye=<yaw>,<pitch>,<distance>|float=<category>/<group>|save
        // (pipe-separated, applied at frame 60).
        private static class Test
        {
            private static readonly string? _spec = Environment.GetEnvironmentVariable("XG_UI_TEST_LAYOUT");

            public static void Update(long frames)
            {
                if (_spec is null || frames != 60)
                    return;
                foreach (string part in _spec.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int eq = part.IndexOf('=');
                    string key = eq < 0 ? part : part[..eq];
                    string value = eq < 0 ? string.Empty : part[(eq + 1)..];
                    float[] numbers = value.Split(',').Select(v => float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f) ? f : 0.0f).ToArray();
                    switch (key)
                    {
                        case "move" when numbers.Length == 4:
                            MainWindow.Set(new MainWindow.State((int)numbers[0], (int)numbers[1], (int)numbers[2], (int)numbers[3], false, false));
                            break;
                        case "maximize":
                        case "fullscreen":
                            if (MainWindow.TryGet(out MainWindow.State current))
                                MainWindow.Set(current with { Maximized = key == "maximize", Fullscreen = key == "fullscreen" });
                            break;
                        case "open":
                            if (ToolsOrNull() is { } tools && FindType(tools, value) is Type type)
                                tools.OpenPanel(type);
                            break;
                        case "editmaterial":
                            MaterialEditorPanel.Open(value);
                            break;
                        case "editmodel":
                            ModelEditorPanel.Open(value);
                            break;
                        case "navfolder":
                            ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.SetFolder(value);
                            break;
                        case "float":
                            ImUI.RegisteredPanels.OfType<ToolsPanel>().FirstOrDefault()?.Dismount(value);
                            break;
                        case "eye" when numbers.Length == 3:
                            ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault()?.SetEye(numbers[0], numbers[1], numbers[2]);
                            break;
                        case "save":
                            _enabled = true;
                            _panelsApplied = true;
                            Save();
                            break;
                    }
                }
                Debug.Log($"[Layout] Test {_spec}");
            }
        }
    }
}
