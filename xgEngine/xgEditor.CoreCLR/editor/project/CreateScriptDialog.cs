// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.RegularExpressions;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Create Script: a modal that writes a new C# script. Folder, name and namespace (following the folder until edited)
    // on top; on the left the options read from [ScriptBase] (Base, Interfaces, Lifecycle, with the attribute's text as
    // tooltips) and the component options (icon through the icon picker, description, required components, sealed,
    // partial); on the right the generated code, rebuilt as options change. Create writes the file; Cancel writes
    // nothing. The shell draws it every frame.
    public static partial class CreateScriptDialog
    {
        private const string PopupId = "Create Script##create_script";
        private const float Width = 820.0f;
        private const float OptionsWidth = 300.0f;
        private const float BodyHeight = 460.0f;
        private const float LabelWidth = 84.0f;
        private const float RowHeight = 22.0f;
        private const string NewStruct = "New struct";
        private const string NoRead = "(none)";

        private static readonly TextBuffer _name = new(128);
        private static readonly TextBuffer _namespace = new(256);
        private static readonly TextBuffer _description = new(512);
        private static readonly FolderField _folderField = new();
        private static readonly IconPicker _iconPicker = new("create_script_icons");
        private static readonly ScriptSpec _spec = new();
        private static readonly HashSet<string> _checked = new(StringComparer.Ordinal);
        private static List<(string Name, int Count)> _namespaces = new();
        private static string _folder = AssetIndex.RootFolder;
        private static bool _noNamespace;
        private static bool _namespaceEdited;
        private static bool _useDescription;
        private static string? _stepSlot;
        private static bool _useRequires = true;
        private static int _delay = -1;
        private static BackgroundTask? _preparing;
        private static volatile bool _prepareCanceled;
        private static bool _open;
        private static bool _focusName;
        private static bool _isOpen;
        private static string _preview = string.Empty;
        private static string? _error;
        private static Vector2 _suggestionsAt;

        public static bool IsOpen => _isOpen || _delay >= 0 || _preparing is not null;

        // Test hooks: types a name, picks options ("Component+IDrawGizmos+OnAttached") or answers (true = Create).
        public static string? HookName { get; set; }
        public static string? HookOptions { get; set; }
        public static bool? HookAnswer { get; set; }

        // Opens after delayFrames frames, writing into folder ("Assets/...").
        public static void Open(string folder, int delayFrames = 2)
        {
            if (_preparing is not null || _isOpen)
                return;
            _folder = AssetIndex.Normalize(folder.Length > 0 ? folder : AssetIndex.RootFolder);
            _delay = Math.Max(delayFrames, 0);
        }

        // Opens it for a Step that gets the slot's component (a type key, empty for any actor).
        public static void OpenStep(string folder, string slotType)
        {
            Open(folder);
            _stepSlot = slotType;
        }

        public static void HookLog() =>
            Debug.Log($"[Debug] Create Script: {(IsOpen ? "open" : "closed")}, error {_error ?? "none"}, {ScriptBases.Entries.Count} option(s)\n{_preview}");

        public static void OnGUI()
        {
            if (_delay >= 0 && _delay-- == 0)
                Prepare();
            if (_open)
            {
                _open = false;
                Gui.OpenPopup(PopupId);
            }
            using var modal = Gui.Modal(PopupId, "Create Script", new Vector2(Width, 0.0f));
            _isOpen = modal.IsOpen;
            if (!modal.IsOpen)
                return;
            if (ProjectService.Assets is not { } assets)
            {
                Gui.Label("No project is open.");
                if (ModuleDialogUI.Buttons("Create", "No project is open") < 0)
                    Gui.ClosePopup();
                return;
            }
            ApplyHooks();
            using (var header = Gui.ScrollArea("##script_header", new Vector2(0.0f, HeaderHeight), ScrollAreaFlags.Padded | ScrollAreaFlags.NoScrollbars))
            {
                if (header.IsOpen)
                {
                    PaintArea(StyleColor.HeaderBg, HeaderHeight);
                    DrawHeader();
                }
            }
            SyncSpec();
            _error = ScriptTemplate.Validate(_spec) ?? CheckFile(assets);
            _preview = ScriptTemplate.Generate(_spec);
            Separator("##sep_top");
            using (Gui.Horizontal(0.0f))
            {
                using (var options = Gui.ScrollArea("##script_options", new Vector2(OptionsWidth, BodyHeight), ScrollAreaFlags.Padded))
                {
                    if (options.IsOpen)
                    {
                        PaintArea(StyleColor.TopBarBg, BodyHeight);
                        DrawOptions();
                    }
                }
                using (var preview = Gui.ScrollArea("##script_preview_area", new Vector2(0.0f, BodyHeight), ScrollAreaFlags.Padded | ScrollAreaFlags.NoScrollbars))
                {
                    if (preview.IsOpen)
                    {
                        PaintArea(StyleColor.TopBarBg, BodyHeight);
                        DrawPreviewCard();
                    }
                }
            }
            Separator("##sep_bottom");
            ModuleDialogUI.Message(_error, true);
            string? warning = _error is null ? AddComponentWarning() : null;
            ModuleDialogUI.Message(warning, true);
            if (warning is null && _error is null)
                Gui.Space(18.0f);
            _iconPicker.OnGUI();
            int answer = _folderField.IsOpen || _iconPicker.IsOpen ? 0 : ModuleDialogUI.Buttons("Create", _error);
            if (HookAnswer is bool hooked)
            {
                HookAnswer = null;
                answer = hooked ? (_error is null ? 1 : 0) : -1;
            }
            if (answer < 0)
                Gui.ClosePopup();
            else if (answer > 0 && Commit(assets))
                Gui.ClosePopup();
        }

        // Opening is a background task: a worker job reads the script bases (reflection over every load context) and the
        // namespaces of the project's scripts, then a main-thread job installs them and opens the modal.
        private static void Prepare()
        {
            if (ProjectService.Assets is not { } assets)
            {
                Begin(new List<(string, int)>());
                return;
            }
            List<string> scripts = assets.Index.Entries
                .Where(e => e.RelPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .Take(1000)
                .Select(e => assets.FullPath(e.RelPath))
                .ToList();
            _prepareCanceled = false;
            BackgroundTask task = BackgroundTasks.Add("Open Create Script", Icon.CSharpFile, () => _prepareCanceled = true, "Preparing");
            _preparing = task;
            task.Start();
            long started = Environment.TickCount64;
            List<ScriptBaseEntry>? entries = null;
            List<Type>? dataStructs = null;
            List<(string, int)>? namespaces = null;
            JobHandle work = Jobs.Schedule(() =>
            {
                task.Report(0.1f, "Reading script bases");
                (entries, dataStructs) = ScriptBases.Collect();
                if (_prepareCanceled)
                    return;
                task.Report(0.6f, "Reading namespaces");
                namespaces = ScanNamespaces(scripts);
                task.Report(1.0f, "Opening");
            });
            Jobs.Schedule(() =>
            {
                BackgroundTasks.Complete(task);
                _preparing = null;
                if (_prepareCanceled || entries is null || dataStructs is null || namespaces is null)
                {
                    Debug.Log("[Scripts] Create Script canceled");
                    return;
                }
                ScriptBases.Install(entries, dataStructs);
                Begin(namespaces);
                Debug.Log($"[Scripts] Create Script ready in {Environment.TickCount64 - started} ms: {entries.Count} option(s), {namespaces.Count} namespace(s)");
            }, JobQueue.Main, work);
        }

        private static void Begin(List<(string, int)> namespaces)
        {
            ComponentCatalog.Invalidate();
            _name.Text = FreeName("NewScript");
            _namespaceEdited = false;
            _noNamespace = false;
            _namespace.Text = NamespaceOf(_folder);
            _description.Text = string.Empty;
            _useDescription = false;
            _useRequires = true;
            _spec.Base = ScriptBases.Find("xg.Component") ?? ScriptBases.OfKind(ScriptBaseKind.Base).FirstOrDefault();
            _spec.Slots.Clear();
            _spec.Slots.Add(null);
            _spec.WriteSlot = 0;
            _spec.Reads.Clear();
            _spec.Requires.Clear();
            if (ComponentCatalog.Types.FirstOrDefault(t => t.Type.FullName == "xg.Transform") is { } transform)
                _spec.Requires.Add(transform.Type);
            _spec.Icon = null;
            _spec.UseIcon = true;
            _spec.Sealed = true;
            _spec.Partial = false;
            _checked.Clear();
            _checked.Add("xg.IComponentUpdate`1");
            _spec.StepSlot = _stepSlot ?? string.Empty;
            if (_stepSlot is not null)
            {
                _spec.Base = ScriptBases.Find("xg.Step") ?? _spec.Base;
                _name.Text = FreeName("NewStep");
                _stepSlot = null;
            }
            _namespaces = namespaces;
            _focusName = true;
            _open = true;
        }

        private static string FreeName(string name)
        {
            string candidate = name;
            for (int i = 2; ProjectService.Assets is { } assets && File.Exists(assets.FullPath($"{_folder}/{candidate}.cs")); i++)
                candidate = name + i;
            return candidate;
        }

        // The project name plus the folders under Assets (a leading Scripts folder left out): Assets/Scripts/Enemies ->
        // SampleGame.Enemies.
        public static string NamespaceOf(string folder)
        {
            List<string> parts = new() { Identifier(ProjectService.Current?.Name ?? "Game") };
            string[] folders = AssetIndex.Normalize(folder).Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
            if (folders.Length > 0 && string.Equals(folders[0], "Scripts", StringComparison.OrdinalIgnoreCase))
                folders = folders[1..];
            parts.AddRange(folders.Select(Identifier).Where(p => p.Length > 0));
            return string.Join(".", parts);
        }

        private static string Identifier(string text)
        {
            string clean = new(text.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return clean.Length > 0 && char.IsDigit(clean[0]) ? "_" + clean : clean;
        }

        [GeneratedRegex(@"^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Multiline)]
        private static partial Regex NamespacePattern();

        private static List<(string, int)> ScanNamespaces(IReadOnlyList<string> scripts)
        {
            Dictionary<string, int> counts = new(StringComparer.Ordinal);
            foreach (string path in scripts)
            {
                if (_prepareCanceled)
                    break;
                try
                {
                    Match match = NamespacePattern().Match(File.ReadAllText(path));
                    if (match.Success)
                        counts[match.Groups[1].Value] = counts.GetValueOrDefault(match.Groups[1].Value) + 1;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value)).ToList();
        }

        private static void DrawHeader()
        {
            using (Gui.Horizontal(4.0f))
            {
                FieldLabel("##folder_label", "Folder");
                bool clicked;
                float width = MathF.Max(Gui.AvailableSize.x - 8.0f, 120.0f);
                using (var canvas = Gui.Canvas("##folder_row", new Vector2(width, RowHeight)))
                {
                    Rect field = Rect.FromXYWH(0.0f, 1.0f, width, RowHeight - 2.0f);
                    Result hit = Gui.HitArea("##folder_pick", field);
                    Gui.Tooltip("Click to choose a folder or create one");
                    DrawField(canvas.Draw, field, _folder, null, hit.Hovered() || _folderField.IsOpen, 24.0f);
                    canvas.Draw.Icon(Icon.Folder, new Vector2(field.min.x + 12.0f, RowHeight * 0.5f), 13.0f, Style.Color(StyleColor.IconObject));
                    clicked = hit.Clicked();
                }
                Rect last = Gui.ItemRect;
                string before = _folder;
                if (_folderField.Popup("##script_folder", clicked, new Vector2(last.max.x - LabelWidth - 4.0f - 260.0f, last.max.y + 3.0f), ref _folder)
                    && !_namespaceEdited && !string.Equals(before, _folder, StringComparison.Ordinal))
                    _namespace.Text = NamespaceOf(_folder);
            }
            using (Gui.Horizontal(4.0f))
            {
                FieldLabel("##name_label", "Name");
                if (_focusName)
                    Gui.FocusNext();
                Gui.TextField("##script_name", _name, "Class name", 0.0f, _focusName ? TextFieldFlags.SetText : TextFieldFlags.None);
                _focusName = false;
            }
            using (Gui.Horizontal(4.0f))
            {
                FieldLabel("##namespace_label", "Namespace");
                using (Gui.Disabled(_noNamespace))
                {
                    if ((Gui.TextField("##script_namespace", _namespace, "Namespace", 0.0f, TextFieldFlags.None) & Result.Changed) != 0)
                        _namespaceEdited = !string.Equals(_namespace.Text.Trim(), NamespaceOf(_folder), StringComparison.Ordinal);
                    bool open;
                    using (var button = Gui.Canvas("##namespace_suggest", new Vector2(RowHeight + 6.0f, RowHeight)))
                    {
                        Rect cell = Rect.FromXYWH(0.0f, 1.0f, RowHeight + 6.0f, RowHeight - 2.0f);
                        Result hit = Gui.HitArea("##suggest", cell);
                        Gui.Tooltip("Namespaces from the folder, the project and existing scripts");
                        bool hot = !_noNamespace && hit.Hovered();
                        button.Draw.RectFilled(cell, Style.Color(hot ? StyleColor.ButtonHover : StyleColor.Button), 3.0f);
                        float cx = cell.Center.x, cy = cell.Center.y;
                        button.Draw.TriangleFilled(new Vector2(cx - 5.0f, cy - 2.5f), new Vector2(cx + 5.0f, cy - 2.5f), new Vector2(cx, cy + 3.5f), Style.Color(StyleColor.Text));
                        open = !_noNamespace && hit.Clicked();
                    }
                    if (open)
                    {
                        Rect item = Gui.ItemRect;
                        _suggestionsAt = new Vector2(item.max.x - LabelWidth - 4.0f - 300.0f, item.max.y + 3.0f);
                        _suggestionList.First = 0;
                        Gui.OpenPopup("namespace_suggestions");
                    }
                }
                using (var toggle = Gui.Canvas("##no_namespace", new Vector2(124.0f, RowHeight)))
                {
                    if (Choice(toggle.Draw, "##no_ns", Rect.FromXYWH(8.0f, 0.0f, 116.0f, RowHeight), "No Namespace", null,
                        "Put the class in the global namespace", _noNamespace, true, false))
                        _noNamespace = !_noNamespace;
                }
            }
            DrawSuggestions();
            Gui.Space(4.0f);
        }

        private static ListState _suggestionList;

        private static void Separator(string id)
        {
            using var canvas = Gui.Canvas(id, new Vector2(MathF.Max(Gui.AvailableSize.x, 1.0f), 1.0f));
            canvas.Draw.RectFilled(Rect.FromXYWH(-20.0f, 0.0f, canvas.Size.x + 40.0f, 1.0f), Style.Color(StyleColor.Border));
        }

        private static void PaintArea(StyleColor color, float height)
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-AreaPadding, -AreaPadding), new Vector2(avail.x + AreaPadding, MathF.Max(avail.y, height) + AreaPadding)),
                Style.Color(color));
        }

        private const float HeaderHeight = 96.0f;

        private const float AreaPadding = 6.0f;
        private const float CardHeaderHeight = 28.0f;
        private static readonly CodePreview _code = new(true) { TopShadow = true };
        private static readonly CodePreview _path = new(false);
        private static long _copiedAt = -10000;

        static CreateScriptDialog() => _code.Copied += () => _copiedAt = Environment.TickCount64;

        // The preview as a card like the Console's detail: a header with the destination path (selectable) and Copy,
        // a shadow under it, then the selectable coloured code.
        private static void DrawPreviewCard()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            bool copied = Environment.TickCount64 - _copiedAt < 1500;
            string label = copied ? "Copied" : "Copy";
            float copyWidth = Gui.MeasureText(label).x + 34.0f;
            Gui.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, CardHeaderHeight + 8.0f), Style.Color(StyleColor.PanelHeaderBg), 4.0f);
            using (Gui.Horizontal(0.0f))
            {
                using (var icon = Gui.Canvas("##preview_icon", new Vector2(28.0f, CardHeaderHeight)))
                    icon.Draw.Icon(Icon.CSharpFile, new Vector2(14.0f, CardHeaderHeight * 0.5f), 14.0f, Style.Color(StyleColor.IconComponent));
                using (Gui.Vertical())
                {
                    using (Gui.Font(FontStyle.Mono))
                        Gui.Space(MathF.Floor((CardHeaderHeight - Gui.MeasureText("Ag").y) * 0.5f));
                    _path.DrawLine("##preview_path", $"{_folder}/{(_spec.Name.Length > 0 ? _spec.Name : "?")}.cs", width - 28.0f - copyWidth - 8.0f);
                }
                Gui.FlexibleSpace();
                using var copy = Gui.Canvas("##preview_copy", new Vector2(copyWidth, CardHeaderHeight));
                Painter draw = copy.Draw;
                Rect button = Rect.FromXYWH(0.0f, 4.0f, copyWidth - 4.0f, CardHeaderHeight - 8.0f);
                Result hit = Gui.HitArea("##copy_code", button);
                Gui.Tooltip(copied ? "Copied to the clipboard" : "Copy the code to the clipboard (Ctrl+C copies the selection)");
                Color32 tint = copied ? _copiedColor : Style.Color(hit.Hovered() ? StyleColor.Text : StyleColor.TextDim);
                if (hit.Hovered() || copied)
                    draw.RectFilled(button, Style.Color(StyleColor.ButtonHover), 3.0f);
                draw.Icon(Icon.File, new Vector2(button.min.x + 12.0f, CardHeaderHeight * 0.5f), 13.0f, tint);
                draw.Text(new Vector2(button.min.x + 23.0f, MathF.Round((CardHeaderHeight - Gui.MeasureText(label).y) * 0.5f)), tint, label);
                if (hit.Clicked())
                {
                    Gui.SetClipboard(_preview);
                    _copiedAt = Environment.TickCount64;
                }
            }
            float codeHeight = MathF.Max(Gui.AvailableSize.y, 40.0f);
            _code.Draw("##script_preview", _preview, new Vector2(width, codeHeight));
        }

        private static readonly Color32 _copiedColor = new(143, 209, 158, 255);

        private static void FieldLabel(string id, string text)
        {
            using var canvas = Gui.Canvas(id, new Vector2(LabelWidth, RowHeight));
            canvas.Draw.Text(new Vector2(2.0f, MathF.Round((RowHeight - Gui.MeasureText(text).y) * 0.5f)), Style.Color(StyleColor.TextDim), text);
        }

        private static void DrawSuggestions()
        {
            using var popup = Gui.Popup("namespace_suggestions", _suggestionsAt, new Vector2(300.0f, 0.0f));
            if (!popup.IsOpen)
                return;
            List<(string Name, string Note)> items = new() { (NamespaceOf(_folder), "from the folder"), (Identifier(ProjectService.Current?.Name ?? "Game"), "project") };
            items.AddRange(_namespaces.Select(n => (n.Name, n.Count == 1 ? "1 script" : $"{n.Count} scripts")));
            HashSet<string> seen = new(StringComparer.Ordinal);
            items = items.Where(i => seen.Add(i.Name)).ToList();
            _suggestionList.Count = items.Count;
            _suggestionList.RowHeight = RowHeight;
            _suggestionList.Flags = ListFlags.None;
            using ListScope list = Gui.List("##ns_list", ref _suggestionList, new Vector2(292.0f, Math.Min(items.Count, DropdownRows) * RowHeight));
            if (!list.IsOpen)
                return;
            string current = _namespace.Text.Trim();
            for (int i = _suggestionList.First; i < _suggestionList.Last; i++)
            {
                (string name, string note) = items[i];
                bool selected = string.Equals(name, current, StringComparison.Ordinal);
                using ListRowScope row = Gui.ListRow(i, selected);
                Painter draw = row.Draw;
                if (selected)
                    EditorStyle.SelectionBar(draw, 0.0f, RowHeight);
                float textY = MathF.Round((RowHeight - Gui.MeasureText(name).y) * 0.5f);
                draw.Text(new Vector2(8.0f, textY), Style.Color(selected ? StyleColor.TextSelected : StyleColor.Text), name);
                float noteWidth = Gui.MeasureText(note).x;
                draw.Text(new Vector2(284.0f - noteWidth, textY), Style.Color(StyleColor.TextDim), note);
                if (row.Clicked)
                {
                    _namespace.Text = name;
                    _namespaceEdited = !string.Equals(name, NamespaceOf(_folder), StringComparison.Ordinal);
                    Gui.ClosePopup();
                }
            }
        }

        private static void SyncSpec()
        {
            _spec.Name = _name.Text.Trim();
            _spec.Namespace = _noNamespace ? null : _namespace.Text.Trim();
            _spec.Description = _useDescription ? _description.Text : string.Empty;
            ScriptShape shape = ScriptTemplate.ShapeOf(_spec.Base);
            _spec.Interfaces.Clear();
            _spec.Lifecycle.Clear();
            foreach (ScriptBaseEntry entry in ScriptBases.Entries)
                if (entry.Kind != ScriptBaseKind.Base && _checked.Contains(entry.Key) && Usable(entry, shape))
                    (entry.Kind == ScriptBaseKind.Interface ? _spec.Interfaces : _spec.Lifecycle).Add(entry);
            if (!_useRequires)
                _spec.Requires.Clear();
        }

        private static bool ClassLike(ScriptShape shape) => shape is ScriptShape.Component or ScriptShape.DataSet or ScriptShape.Class or ScriptShape.Interface or ScriptShape.Step;

        private static bool Usable(ScriptBaseEntry entry, ScriptShape shape) =>
            !entry.Planned && ClassLike(shape) && entry.WorksWith(_spec.Base) && !(entry.Type.IsGenericTypeDefinition && entry.Project);

        private static string? CheckFile(AssetDatabase assets)
        {
            if (!_folder.StartsWith(AssetIndex.RootFolder, StringComparison.OrdinalIgnoreCase))
                return "Choose a folder under Assets";
            string path = $"{_folder}/{_spec.Name}.cs";
            return File.Exists(assets.FullPath(path)) ? $"{path} already exists" : null;
        }

        private static string? AddComponentWarning()
        {
            ScriptShape shape = ScriptTemplate.ShapeOf(_spec.Base);
            if (!ScriptTemplate.IsComponent(shape) || _spec.UseIcon || _spec.Interfaces.Any(i => i.Key == "xg.IComponentUpdate`1"))
                return null;
            return "Add Component won't list it: it needs [ComponentIcon] or IComponentUpdate";
        }

        private static void DrawOptions()
        {
            ScriptShape shape = ScriptTemplate.ShapeOf(_spec.Base);
            bool classLike = ClassLike(shape);
            bool component = ScriptTemplate.IsComponent(shape);

            using (var card = Gui.Card("##card_base", "Base", Icon.Code, null, Style.Color(StyleColor.Icon), ref _openBase))
            {
                if (card.IsOpen)
                {
                    float width = MathF.Max(Gui.AvailableSize.x - 2.0f, 120.0f);
                    foreach (ScriptBaseEntry entry in ScriptBases.OfKind(ScriptBaseKind.Base))
                    {
                        bool on = _spec.Base?.Key == entry.Key;
                        if (Row("##base_" + entry.Key, entry.Label, Badge(entry), entry.Tooltip, on, !entry.Planned, ToggleDot.Radio, width) && !on)
                            _spec.Base = entry;
                        if (on && ScriptTemplate.ShapeOf(entry) == ScriptShape.DataSet)
                            DrawSlots(width);
                        if (on && _spec.StepSlot.Length > 0 && ScriptTemplate.ShapeOf(entry) is ScriptShape.Step or ScriptShape.StepFunction)
                            Gui.PropertyLabel("    Gets the Slot as", ScriptTemplate.StepSlotName(_spec));
                    }
                }
            }

            using (var card = Gui.Card("##card_interfaces", "Interfaces", Icon.Link, null, Style.Color(StyleColor.Icon), ref _openInterfaces))
            {
                if (card.IsOpen)
                {
                    float width = MathF.Max(Gui.AvailableSize.x - 2.0f, 120.0f);
                    foreach (ScriptBaseEntry entry in ScriptBases.OfKind(ScriptBaseKind.Interface))
                    {
                        bool usable = Usable(entry, shape);
                        bool on = usable && _checked.Contains(entry.Key);
                        string tooltip = entry.Tooltip + (usable || entry.Planned ? string.Empty : "\n\nNot available with the selected base.");
                        if (Row("##if_" + entry.Key, entry.Label, Badge(entry), tooltip, on, usable, ToggleDot.Check, width))
                            Toggle(entry.Key);
                        if (on && entry.Key == "xg.IComponentDataUpdate`2")
                            DrawDataUpdate();
                    }
                }
            }

            using (var card = Gui.Card("##card_lifecycle", "Lifecycle", Icon.Clock, null, Style.Color(StyleColor.Icon), ref _openLifecycle))
            {
                if (card.IsOpen)
                {
                    float width = MathF.Max(Gui.AvailableSize.x - 2.0f, 120.0f);
                    foreach (ScriptBaseEntry entry in ScriptBases.OfKind(ScriptBaseKind.Lifecycle))
                    {
                        bool usable = Usable(entry, shape);
                        string tooltip = entry.Tooltip + (usable || entry.Planned ? string.Empty : "\n\nNot available with the selected base.");
                        if (Row("##lc_" + entry.Key, entry.Label, Badge(entry), tooltip, usable && _checked.Contains(entry.Key), usable, ToggleDot.Check, width))
                            Toggle(entry.Key);
                    }
                }
            }

            using (var card = Gui.Card("##card_options", "Options", Icon.Settings, null, Style.Color(StyleColor.Icon), ref _openOptions))
            {
                if (card.IsOpen)
                {
                    float width = MathF.Max(Gui.AvailableSize.x - 2.0f, 120.0f);
                    DrawIconRow(width, component);
                    if (Row("##opt_desc", "[ComponentDescription]", null, "A sentence or two Add Component shows for this component", component && _useDescription, component, ToggleDot.Check, width))
                        _useDescription = !_useDescription;
                    if (component && _useDescription)
                        Gui.TextField("##script_description", _description, "What it does", 0.0f, TextFieldFlags.None);
                    if (Row("##opt_req", "[RequireComponent]", null, "Adding this component also adds the components listed here", component && _useRequires, component, ToggleDot.Check, width))
                        _useRequires = !_useRequires;
                    if (component && _useRequires)
                        DrawRequires();
                    bool canSeal = classLike || shape == ScriptShape.Value;
                    if (Row("##opt_sealed", "sealed", null, "Nothing can derive from this class", canSeal && _spec.Sealed, canSeal, ToggleDot.Check, width))
                        _spec.Sealed = !_spec.Sealed;
                    if (Row("##opt_partial", "partial", null, "Lets the type be split across files, for example with generated code", _spec.Partial, true, ToggleDot.Check, width))
                        _spec.Partial = !_spec.Partial;
                }
            }
        }

        private static bool _openBase = true;
        private static bool _openInterfaces = true;
        private static bool _openLifecycle = true;
        private static bool _openOptions = true;

        private static string? Badge(ScriptBaseEntry entry) => entry.Planned ? "planned" : entry.Project ? "project" : null;

        private static void Toggle(string key)
        {
            if (!_checked.Remove(key))
                _checked.Add(key);
        }

        private static bool Row(string id, string label, string? badge, string? tooltip, bool on, bool enabled, ToggleDot dot, float width)
        {
            using var canvas = Gui.Canvas(id, new Vector2(width, RowHeight));
            return Choice(canvas.Draw, id, Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), label, badge, tooltip, on, enabled, dot == ToggleDot.Radio);
        }

        // A plain checkbox (or radio button) with its label on the right and an optional dim chip after it; returns true
        // when an enabled row was clicked.
        // The option clicked last: its tooltip stays hidden until the mouse leaves it, so the change itself is the feedback.
        private static string? _tooltipHiddenFor;

        private static bool Choice(Painter draw, string id, Rect rect, string label, string? badge, string? tooltip, bool on, bool enabled, bool radio)
        {
            using var scope = Gui.Id(id);
            Result hit = Gui.HitArea("##hit", rect);
            if (enabled && hit.Clicked())
                _tooltipHiddenFor = id;
            else if (_tooltipHiddenFor == id && !hit.Hovered())
                _tooltipHiddenFor = null;
            if (!string.IsNullOrEmpty(tooltip) && _tooltipHiddenFor != id)
                Gui.Tooltip(tooltip);
            bool hovered = enabled && hit.Hovered();
            float cy = rect.min.y + rect.Height * 0.5f;
            const float box = 14.0f;
            Vector2 center = new(rect.min.x + 2.0f + box * 0.5f, cy);
            Color32 accent = Style.Color(StyleColor.Accent);
            Color32 edge = Style.Color(hovered ? StyleColor.TextDim : StyleColor.Border);
            Color32 fill = Style.Color(StyleColor.SegmentBg);
            byte alpha = enabled ? (byte)255 : (byte)110;
            if (radio)
            {
                draw.CircleFilled(center, box * 0.5f, WithAlpha(fill, alpha));
                draw.Circle(center, box * 0.5f, WithAlpha(on ? accent : edge, alpha));
                if (on)
                    draw.CircleFilled(center, box * 0.25f, WithAlpha(accent, alpha));
            }
            else
            {
                Rect square = Rect.FromXYWH(center.x - box * 0.5f, cy - box * 0.5f, box, box);
                draw.RectFilled(square, WithAlpha(on ? accent : fill, alpha), 2.0f);
                if (!on)
                    draw.Rect(square, WithAlpha(edge, alpha), 2.0f);
                else
                {
                    Span<Vector2> tick = stackalloc Vector2[] { new(square.min.x + 3.0f, cy), new(square.min.x + 6.0f, cy + 3.0f), new(square.max.x - 3.0f, cy - 3.5f) };
                    draw.Polyline(tick, WithAlpha(Style.Color(StyleColor.TextOnAccent), alpha), false, 1.8f);
                }
            }
            float x = rect.min.x + box + 10.0f;
            Color32 text = WithAlpha(Style.Color(StyleColor.Text), enabled ? (byte)255 : (byte)100);
            float textHeight = Gui.MeasureText("Ag").y;
            draw.Text(new Vector2(x, MathF.Round(cy - textHeight * 0.5f)), text, label);
            if (badge is not null)
            {
                x += Gui.MeasureText(label).x + 6.0f;
                Vector2 size = Gui.MeasureText(badge);
                Rect chip = Rect.FromXYWH(x, cy - 8.0f, size.x + 12.0f, 16.0f);
                draw.RectFilled(chip, Style.Color(StyleColor.SegmentBg), 8.0f);
                draw.Text(new Vector2(chip.min.x + 6.0f, MathF.Round(cy - size.y * 0.5f)), WithAlpha(Style.Color(StyleColor.TextDim), alpha), badge);
            }
            return enabled && hit.Clicked();
        }

        private static Color32 WithAlpha(Color32 color, byte alpha) => new(color.r, color.g, color.b, (byte)(color.a * alpha / 255));

        private static void DrawIconRow(float width, bool component)
        {
            if (Row("##opt_icon", "[ComponentIcon]", null, "Icon in the Inspector and Add Component; also lists the class in Add Component",
                component && _spec.UseIcon, component, ToggleDot.Check, width))
                _spec.UseIcon = !_spec.UseIcon;
            if (!component || !_spec.UseIcon)
                return;
            ComponentIcon resolved = EditorIcons.Resolve(_spec.Icon, Icon.Script, Style.Color(StyleColor.IconComponent));
            string name = _spec.Icon is { } icon ? AssetNames.DisplayName(icon.Name) : nameof(Icon.Script);
            float width2 = MathF.Max(Gui.AvailableSize.x - 4.0f, 120.0f);
            using (Gui.Id("script_icon"))
            using (var canvas = Gui.Canvas("##icon_row", new Vector2(width2, RowHeight)))
            {
                Rect field = Rect.FromXYWH(Indent, 1.0f, width2 - Indent, RowHeight - 2.0f);
                Result pick = Gui.HitArea("##pick", field);
                Gui.Tooltip("Choose the icon (the same choices as Change Icon)");
                DrawField(canvas.Draw, field, name, _spec.Icon is null ? "default" : null, pick.Hovered() || _iconPicker.IsOpen, 22.0f);
                resolved.Draw(canvas.Draw, new Vector2(field.min.x + 12.0f, RowHeight * 0.5f), 14.0f);
                if (pick.Clicked())
                    _iconPicker.Open(_spec.Icon, Icon.Script, chosen => _spec.Icon = chosen);
            }
        }

        // A dropdown field: inset well, text (after textX), an optional dim chip and a down arrow.
        private static void DrawField(Painter draw, Rect field, string text, string? chip, bool hot, float textX = 7.0f)
        {
            float cy = field.min.y + field.Height * 0.5f;
            EditorStyle.FieldFrame(draw, field, hot);
            float right = field.max.x - 22.0f;
            if (chip is not null)
            {
                Vector2 size = Gui.MeasureText(chip);
                Rect pill = Rect.FromXYWH(right - size.x - 12.0f, cy - 8.0f, size.x + 12.0f, 16.0f);
                draw.RectFilled(pill, Style.Color(StyleColor.SegmentBg), 8.0f);
                draw.Text(new Vector2(pill.min.x + 6.0f, MathF.Round(cy - size.y * 0.5f)), Style.Color(StyleColor.TextDim), chip);
                right = pill.min.x - 4.0f;
            }
            draw.PushClip(Rect.FromXYWH(field.min.x + 2.0f, field.min.y, MathF.Max(right - field.min.x - 2.0f, 0.0f), field.Height));
            draw.Text(new Vector2(field.min.x + textX, MathF.Round(cy - Gui.MeasureText(text).y * 0.5f)), Style.Color(StyleColor.Text), text);
            draw.PopClip();
            float ax = field.max.x - 11.0f;
            draw.TriangleFilled(new Vector2(ax - 4.0f, cy - 2.0f), new Vector2(ax + 4.0f, cy - 2.0f), new Vector2(ax, cy + 3.0f), Style.Color(StyleColor.TextDim));
        }

        private const float Indent = 24.0f;

        private static readonly Dictionary<string, Vector2> _dropdownAt = new(StringComparer.Ordinal);
        private static ListState _dropdownList;
        private static float _dropdownWidth = 200.0f;
        private const int DropdownRows = 10;

        // One list row: an optional dim label, a dropdown field and, when removable, a trash icon on the right. The
        // choices open as a plain striped list under the field. Returns true when the trash icon was clicked; changed
        // reports a new choice.
        private static bool ListRow(string id, ref int index, IReadOnlyList<string> items, bool canRemove, out bool changed, string? label = null, bool removable = true)
        {
            changed = false;
            bool removed = false;
            bool clicked = false;
            float width = MathF.Max(Gui.AvailableSize.x - 4.0f, 120.0f);
            float fieldX = Indent + (label is null ? 0.0f : 52.0f);
            float fieldRight = removable ? width - RowHeight - 2.0f : width;
            using (Gui.Id(id))
            {
                using (var canvas = Gui.Canvas("##row", new Vector2(width, RowHeight)))
                {
                    Painter draw = canvas.Draw;
                    float cy = RowHeight * 0.5f;
                    if (label is not null)
                        draw.Text(new Vector2(Indent, MathF.Round(cy - Gui.MeasureText(label).y * 0.5f)), Style.Color(StyleColor.TextDim), label);
                    Rect field = Rect.FromXYWH(fieldX, 1.0f, fieldRight - fieldX, RowHeight - 2.0f);
                    Result open = Gui.HitArea("##field", field);
                    string text = index >= 0 && index < items.Count ? items[index] : string.Empty;
                    DrawField(draw, field, text, null, open.Hovered());
                    clicked = open.Clicked();
                    if (removable)
                    {
                        Rect trash = Rect.FromXYWH(width - RowHeight + 2.0f, 2.0f, RowHeight - 4.0f, RowHeight - 4.0f);
                        Result hit = Gui.HitArea("##remove", trash);
                        if (canRemove)
                            Gui.Tooltip("Remove");
                        bool hovered = canRemove && hit.Hovered();
                        draw.Icon(Icon.Trash, trash.Center, 13.0f, WithAlpha(Style.Color(hovered ? StyleColor.Text : StyleColor.Icon), canRemove ? (byte)255 : (byte)90));
                        removed = canRemove && hit.Clicked();
                    }
                }
                if (clicked)
                {
                    Rect last = Gui.ItemRect;
                    float lastX = removable ? width - RowHeight + 2.0f : fieldX;
                    _dropdownAt[id] = new Vector2(last.min.x - lastX + fieldX, last.max.y + 3.0f);
                    _dropdownWidth = fieldRight - fieldX;
                    _dropdownList.First = 0;
                    Gui.OpenPopup("dropdown");
                }
                using var popup = Gui.Popup("dropdown", _dropdownAt.GetValueOrDefault(id), new Vector2(_dropdownWidth, 0.0f));
                if (popup.IsOpen)
                {
                    _dropdownList.Count = items.Count;
                    _dropdownList.RowHeight = RowHeight;
                    _dropdownList.Flags = ListFlags.None;
                    float height = Math.Min(items.Count, DropdownRows) * RowHeight;
                    using ListScope list = Gui.List("##choices", ref _dropdownList, new Vector2(_dropdownWidth - 8.0f, height));
                    if (list.IsOpen)
                    {
                        for (int i = _dropdownList.First; i < _dropdownList.Last; i++)
                        {
                            using ListRowScope row = Gui.ListRow(i, i == index);
                            if (i == index)
                                EditorStyle.SelectionBar(row.Draw, 0.0f, RowHeight);
                            row.Draw.Text(new Vector2(8.0f, MathF.Round((RowHeight - Gui.MeasureText(items[i]).y) * 0.5f)),
                                Style.Color(i == index ? StyleColor.TextSelected : StyleColor.Text), items[i]);
                            if (row.Clicked)
                            {
                                changed = i != index;
                                index = i;
                                Gui.ClosePopup();
                            }
                        }
                    }
                }
            }
            return removed;
        }

        // "+ label" as an accent link under a list; returns true when clicked.
        private static bool AddLink(string id, string label, bool enabled, string tooltip)
        {
            Vector2 text = Gui.MeasureText(label);
            float width = text.x + 22.0f;
            using (Gui.Horizontal(0.0f))
            {
                Gui.Space(Indent);
                using var scope = Gui.Id(id);
                using var canvas = Gui.Canvas("##link_row", new Vector2(width, RowHeight));
                Rect rect = Rect.FromXYWH(0.0f, 0.0f, width, RowHeight);
                Result hit = Gui.HitArea("##link", rect);
                Gui.Tooltip(tooltip);
                bool hovered = enabled && hit.Hovered();
                Color32 color = Style.Color(!enabled ? StyleColor.TextDim : hovered ? StyleColor.AccentHover : StyleColor.Accent);
                float cy = RowHeight * 0.5f;
                canvas.Draw.Icon(Icon.Plus, new Vector2(7.0f, cy), 12.0f, color);
                float y = MathF.Round(cy - text.y * 0.5f);
                canvas.Draw.Text(new Vector2(18.0f, y), color, label);
                if (hovered)
                    canvas.Draw.Line(new Vector2(18.0f, y + text.y), new Vector2(18.0f + text.x, y + text.y), color);
                return enabled && hit.Clicked();
            }
        }

        private static void DrawSlots(float width)
        {
            List<string> choices = new() { NewStruct };
            choices.AddRange(ScriptBases.DataStructs.Select(CSharpNames.Of));
            for (int i = 0; i < _spec.Slots.Count; i++)
            {
                int index = _spec.Slots[i] is Type type ? Math.Max(ScriptBases.DataStructs.ToList().FindIndex(t => t.FullName == type.FullName) + 1, 0) : 0;
                if (ListRow("slot" + i, ref index, choices, _spec.Slots.Count > 1, out bool changed))
                {
                    _spec.Slots.RemoveAt(i);
                    break;
                }
                if (changed)
                    _spec.Slots[i] = index == 0 ? null : ScriptBases.DataStructs[index - 1];
            }
            if (AddLink("##add_slot", "Add Data", _spec.Slots.Count < ScriptTemplate.MaxSlots, $"Add another data struct (up to {ScriptTemplate.MaxSlots})"))
                _spec.Slots.Add(null);
            _spec.WriteSlot = Math.Clamp(_spec.WriteSlot, 0, _spec.Slots.Count - 1);
        }

        private static void DrawDataUpdate()
        {
            List<string> slots = Enumerable.Range(0, _spec.Slots.Count).Select(i => ScriptTemplate.SlotName(_spec, i)).ToList();
            int write = _spec.WriteSlot;
            ListRow("write", ref write, slots, false, out bool writeChanged, "Write", false);
            if (writeChanged)
                _spec.WriteSlot = write;
            List<string> choices = new() { NoRead };
            choices.AddRange(ScriptBases.DataStructs.Select(CSharpNames.Of));
            int shown = Math.Min(_spec.Reads.Count + 1, ScriptTemplate.MaxReads);
            for (int i = 0; i < shown; i++)
            {
                int index = i < _spec.Reads.Count ? ScriptBases.DataStructs.ToList().FindIndex(t => t.FullName == _spec.Reads[i].FullName) + 1 : 0;
                ListRow("read" + i, ref index, choices, false, out bool readChanged, $"Read {i + 1}", false);
                if (!readChanged)
                    continue;
                if (index == 0)
                {
                    if (i < _spec.Reads.Count)
                        _spec.Reads.RemoveAt(i);
                }
                else if (i < _spec.Reads.Count)
                    _spec.Reads[i] = ScriptBases.DataStructs[index - 1];
                else
                    _spec.Reads.Add(ScriptBases.DataStructs[index - 1]);
                break;
            }
        }

        private static void DrawRequires()
        {
            List<ComponentType> types = ComponentCatalog.Types.ToList();
            List<string> names = types.Select(t => t.Name).ToList();
            for (int i = 0; i < _spec.Requires.Count; i++)
            {
                int index = Math.Max(types.FindIndex(t => TypeBridge.SameType(t.Type, _spec.Requires[i])), 0);
                if (ListRow("req" + i, ref index, names, true, out bool changed))
                {
                    _spec.Requires.RemoveAt(i);
                    break;
                }
                if (changed && index < types.Count)
                    _spec.Requires[i] = types[index].Type;
            }
            ComponentType? next = types.FirstOrDefault(t => !_spec.Requires.Any(r => TypeBridge.SameType(r, t.Type)));
            if (AddLink("##add_req", "Add Component", next is not null, "Require another component") && next is not null)
                _spec.Requires.Add(next.Type);
            for (int i = _spec.Requires.Count - 1; i > 0; i--)
                if (_spec.Requires.Take(i).Any(r => TypeBridge.SameType(r, _spec.Requires[i])))
                    _spec.Requires.RemoveAt(i);
        }

        private static bool Commit(AssetDatabase assets)
        {
            string text = ScriptTemplate.Generate(_spec);
            using IDisposable? entry = AssetUndo.Group($"Create Script {_spec.Name}");
            if (assets.CreateAsset(_folder, _spec.Name + ".cs", text) is not string path)
            {
                _error = "It couldn't be created (see the Console)";
                return false;
            }
            AssetUndo.Created(path);
            Debug.Log($"[Assets] Created {path}");
            Selection.Set(new AssetRef(path));
            ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.SelectPath(path);
            return true;
        }

        private static void ApplyHooks()
        {
            if (HookName is string name)
            {
                HookName = null;
                _name.Text = name;
                _focusName = true;
            }
            if (HookOptions is string options)
            {
                HookOptions = null;
                foreach (string option in options.Split('+', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (ScriptBases.Find(option) is not { } entry)
                    {
                        Debug.LogWarning($"[Debug] Create Script hook: no option named {option}");
                        continue;
                    }
                    if (entry.Kind == ScriptBaseKind.Base)
                        _spec.Base = entry;
                    else
                        _checked.Add(entry.Key);
                }
            }
        }
    }
}
