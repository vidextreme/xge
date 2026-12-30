// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The property rows of one .xgk: shared by the Create Kit Folder dialog and the Kits panel's Assembly Settings tab.
    internal sealed class KitAssemblyEditor
    {
        private static readonly string[] _platforms = { "Editor", "Runtime" };
        private static int _count;

        private readonly string _uid = "xgk" + Interlocked.Increment(ref _count);
        private readonly TextBuffer _name = new(128);
        private readonly TextBuffer _include = new(256);
        private readonly TextBuffer _version = new(32);
        private readonly TextBuffer _description = new(512);
        private readonly List<TextBuffer> _defines = new();
        private int _picking = -1;
        private bool _includeOpen;

        public KitAssembly Value { get; private set; } = new();
        public bool ShowPlatform { get; set; } = true;
        // Placeholders: the Create dialog's name and namespace follow the kit name while their fields are empty.
        public string? NameHint { get; private set; }
        // False in the Kits panel: an existing .xgk's folder is shown, not moved.
        public bool FolderEditable { get; set; } = true;
        // The kit folder, for the Include Folder picker's folder list (null when it doesn't exist yet).
        public string? Root { get; set; }
        // Assemblies this one may reference besides the SDK: other kits' and the same kit's assemblies.
        public Func<IEnumerable<string>>? KitAssemblies { get; set; }
        // Assembly names known to be editor-only, for the runtime warning.
        public Func<string, bool>? IsEditorAssembly { get; set; }
        public bool Open { get; set; } = true;

        public void Load(KitAssembly assembly, bool placeholders = false)
        {
            Value = assembly.Clone();
            _name.Text = placeholders ? string.Empty : Value.Name;
            _include.Text = Value.IncludeFolder;
            _version.Text = Value.Version;
            _description.Text = Value.Description;
            _defines.Clear();
            foreach (string define in Value.Defines)
                _defines.Add(new TextBuffer(128) { Text = define });
            NameHint = placeholders ? Value.Name : null;
        }

        // Follows the kit name while the name and namespace fields are empty.
        public void Follow(string kitName)
        {
            KitAssembly fresh = KitRules.DefaultAssembly(kitName.Length > 0 ? kitName : "Kit", Value.Platform);
            NameHint = fresh.Name;
            if (_name.Text.Trim().Length == 0)
                Value.Name = fresh.Name;
        }

        public bool HasRuntimeEditorReference =>
            !Value.IsEditor && Value.References.Any(r => KitRules.IsEditorSdkReference(r) || (IsEditorAssembly?.Invoke(r) ?? false));

        // Returns true when something changed.
        public bool OnGUI()
        {
            bool changed = false;
            using var id = Gui.Id(_uid);
            float labelWidth = KitGui.LabelWidth(Gui.AvailableSize.x);
            if (TextRow("Name", _name, NameHint, labelWidth, "Assembly and output DLL name"))
            {
                Value.Name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : NameHint ?? string.Empty;
                changed = true;
            }
            if (TextRow("Version", _version, "1.0.0", labelWidth, "The DLL's assembly version (major.minor.patch)"))
            {
                Value.Version = _version.Text.Trim();
                changed = true;
            }
            if (Value.Version.Length > 0 && !KitRules.IsVersion(Value.Version))
                KitGui.Message("##bad_version", "Use major.minor.patch, like 1.0.0", KitGui.ErrorText, Icon.Error);
            if (TextRow("Description", _description, "Optional", labelWidth, "The DLL's assembly description"))
            {
                Value.Description = _description.Text.Trim();
                changed = true;
            }
            if (ShowPlatform)
            {
                int platform = Value.IsEditor ? 0 : 1;
                if (Gui.Combo("Platform", ref platform, _platforms))
                {
                    Value.Platform = platform == 0 ? KitPlatform.Editor : KitPlatform.Runtime;
                    changed = true;
                }
                Gui.Tooltip("Editor assemblies never ship in a player build");
            }
            changed |= IncludeRow(labelWidth);
            bool auto = Value.AutoReferenced;
            if (Gui.Checkbox("Auto Referenced", ref auto))
            {
                Value.AutoReferenced = auto;
                changed = true;
            }
            Gui.Tooltip("Project scripts reference this assembly without listing it");
            bool unsafeCode = Value.AllowUnsafe;
            if (Gui.Checkbox("Allow Unsafe Code", ref unsafeCode))
            {
                Value.AllowUnsafe = unsafeCode;
                changed = true;
            }
            Gui.Tooltip("Lets the scripts use unsafe code and pointers");
            bool embed = Value.EmbedAssets;
            if (Gui.Checkbox("Embed Assets", ref embed))
            {
                Value.EmbedAssets = embed;
                changed = true;
            }
            Gui.Tooltip("Assets in the folder become embedded resources of the DLL");
            changed |= ReferenceRows(labelWidth);
            changed |= DefineRows(labelWidth);
            if (HasRuntimeEditorReference)
                KitGui.Message("##runtime_editor", "Runtime assembly references an editor assembly", KitGui.WarnColor);
            return changed;
        }

        private static bool TextRow(string label, TextBuffer buffer, string? hint, float labelWidth, string? tooltip)
        {
            bool changed;
            using (Gui.Horizontal(0.0f))
            {
                KitGui.LabelCell("##l_" + label, label, labelWidth);
                if (tooltip is not null)
                    Gui.Tooltip(tooltip);
                changed = Gui.TextField("##t_" + label, buffer, hint, 0.0f);
            }
            return changed;
        }

        private bool IncludeRow(float labelWidth)
        {
            bool changed = false;
            using (Gui.Horizontal(0.0f))
            {
                KitGui.LabelCell("##l_include", "Folder", labelWidth);
                Gui.Tooltip("Where the .xgk is in the kit; that folder and its subfolders compile into the DLL");
                using var canvas = Gui.Canvas("##include", new Vector2(0.0f, KitGui.Row));
                Painter draw = canvas.Draw;
                Rect rect = Rect.FromXYWH(0.0f, 0.0f, canvas.Bounds.Width, KitGui.Row);
                Result hit = FolderEditable ? Gui.HitArea("##include_hit", rect) : Result.None;
                KitGui.Well(draw, rect, hit.Hovered(), _includeOpen);
                draw.Icon(Icon.Folder, new Vector2(11.0f, 11.0f), 12.0f, Style.Color(StyleColor.IconObject));
                string folder = KitRules.NormalizeFolder(Value.IncludeFolder);
                using (Gui.Font(FontStyle.Mono))
                    draw.Text(new Vector2(22.0f, KitGui.TextY(0.0f, KitGui.Row)), folder.Length > 0 ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim), folder.Length > 0 ? folder + "/" : "Kit root");
                if (!FolderEditable)
                    return false;
                draw.RectFilled(Rect.FromXYWH(rect.max.x - 22.0f, 1.0f, 21.0f, KitGui.Row - 2.0f), new Color32(50, 50, 50, 255), 2.0f);
                KitGui.Ellipsis(draw, new Vector2(rect.max.x - 11.0f, 11.0f), Style.Color(StyleColor.Text));
                if (hit.Clicked())
                {
                    _include.Text = Value.IncludeFolder;
                    _includeOpen = true;
                    Gui.OpenPopup("##include_pop");
                }
                using var popup = Gui.Popup("##include_pop", new Vector2(0.0f, KitGui.Row + 2.0f), new Vector2(MathF.Max(rect.Width, 220.0f), 0.0f), 6.0f);
                if (!popup.IsOpen)
                {
                    _includeOpen = false;
                    return false;
                }
                using (Gui.Font(FontStyle.Mono))
                    if (Gui.TextField("##include_text", _include, "Kit root", 0.0f))
                    {
                        Value.IncludeFolder = _include.Text.Trim();
                        changed = true;
                    }
                if (Root is string root && Directory.Exists(root))
                {
                    List<string> folders = new() { "." };
                    try
                    {
                        folders.AddRange(Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                            .Select(d => Path.GetRelativePath(root, d).Replace('\\', '/'))
                            .Where(d => !d.Split('/').Any(p => p.StartsWith('.') || p is "obj" or "bin"))
                            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).Take(40));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                    using var list = Gui.Canvas("##include_list", new Vector2(MathF.Max(rect.Width, 220.0f) - 12.0f, folders.Count * 20.0f));
                    for (int i = 0; i < folders.Count; i++)
                    {
                        Rect row = Rect.FromXYWH(0.0f, i * 20.0f, list.Bounds.Width, 20.0f);
                        Result pick = Gui.HitArea("##inc_" + i, row);
                        bool current = string.Equals(KitRules.NormalizeFolder(Value.IncludeFolder), folders[i] == "." ? string.Empty : folders[i], StringComparison.OrdinalIgnoreCase);
                        if (current || pick.Hovered())
                            list.Draw.RectFilled(row, current ? Style.Color(StyleColor.Selection) : Style.Color(StyleColor.ButtonHover), 2.0f);
                        list.Draw.Icon(Icon.Folder, new Vector2(10.0f, row.min.y + 10.0f), 12.0f, Style.Color(StyleColor.IconObject));
                        using (Gui.Font(FontStyle.Mono))
                            list.Draw.Text(new Vector2(22.0f, KitGui.TextY(row.min.y, 20.0f)), Style.Color(StyleColor.Text), folders[i] == "." ? "./" : folders[i] + "/");
                        if (pick.Clicked())
                        {
                            Value.IncludeFolder = folders[i] == "." ? string.Empty : folders[i];
                            changed = true;
                            Gui.ClosePopup();
                        }
                    }
                }
            }
            return changed;
        }

        private IReadOnlyList<string> ReferenceOptions(string? keep)
        {
            IEnumerable<string> sdk = KitRules.RuntimeSdkReferences.Concat(Value.IsEditor ? KitRules.EditorSdkReferences.Where(r => r != "xgEditor.CoreCLR") : Array.Empty<string>());
            IEnumerable<string> kits = KitAssemblies?.Invoke() ?? Array.Empty<string>();
            return sdk.Concat(kits)
                .Where(r => !string.Equals(r, Value.Name, StringComparison.OrdinalIgnoreCase))
                .Where(r => string.Equals(r, keep, StringComparison.OrdinalIgnoreCase) || !Value.References.Contains(r, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private bool ReferenceRows(float labelWidth)
        {
            bool changed = false;
            string label = $"References ({Value.References.Count})";
            int remove = -1;
            for (int i = 0; i <= Value.References.Count; i++)
            {
                bool add = i == Value.References.Count;
                using (Gui.Horizontal(0.0f))
                {
                    KitGui.LabelCell("##l_ref" + i, i == 0 ? label : string.Empty, labelWidth);
                    using var canvas = Gui.Canvas("##ref" + i, new Vector2(0.0f, KitGui.Row));
                    Painter draw = canvas.Draw;
                    float width = canvas.Bounds.Width;
                    Rect button = Rect.FromXYWH(width - 20.0f, 1.0f, 20.0f, 20.0f);
                    if (add)
                    {
                        if (Value.References.Count == 0)
                            draw.Text(new Vector2(2.0f, KitGui.TextY(0.0f, KitGui.Row)), Style.Color(StyleColor.TextDim), "None");
                        bool any = ReferenceOptions(null).Count > 0;
                        if (KitGui.GlyphButton(draw, "##ref_add", button, KitGui.Plus, any ? "Add a reference" : "Nothing left to reference", any))
                        {
                            _picking = i;
                            Gui.OpenPopup("##ref_pop" + i);
                        }
                    }
                    else
                    {
                        Rect well = Rect.FromXYWH(0.0f, 0.0f, width - 24.0f, KitGui.Row);
                        Result hit = Gui.HitArea("##ref_hit" + i, well);
                        KitGui.Well(draw, well, hit.Hovered(), _picking == i);
                        draw.Icon(Icon.Object, new Vector2(11.0f, 11.0f), 12.0f, Style.Color(StyleColor.TextDim));
                        draw.Text(new Vector2(22.0f, KitGui.TextY(0.0f, KitGui.Row)), Style.Color(StyleColor.Text), KitGui.Fit(Value.References[i], well.Width - 46.0f));
                        draw.RectFilled(Rect.FromXYWH(well.max.x - 20.0f, 1.0f, 19.0f, KitGui.Row - 2.0f), new Color32(50, 50, 50, 255), 2.0f);
                        KitGui.Chevron(draw, new Vector2(well.max.x - 10.5f, 11.0f), true, Style.Color(StyleColor.Text));
                        if (hit.Clicked())
                        {
                            _picking = i;
                            Gui.OpenPopup("##ref_pop" + i);
                        }
                        if (KitGui.GlyphButton(draw, "##ref_rm" + i, button, KitGui.Minus, "Remove this reference"))
                            remove = i;
                    }
                    using var popup = Gui.Popup("##ref_pop" + i, new Vector2(0.0f, KitGui.Row + 2.0f), new Vector2(MathF.Max(width - 24.0f, 220.0f), 0.0f), 4.0f);
                    if (popup.IsOpen)
                    {
                        IReadOnlyList<string> options = ReferenceOptions(add ? null : Value.References[i]);
                        using var list = Gui.Canvas("##ref_list", new Vector2(MathF.Max(width - 24.0f, 220.0f) - 8.0f, MathF.Max(options.Count, 1) * 20.0f));
                        if (options.Count == 0)
                            list.Draw.Text(new Vector2(6.0f, 2.0f), Style.Color(StyleColor.TextDim), "Nothing left to reference");
                        for (int o = 0; o < options.Count; o++)
                        {
                            Rect row = Rect.FromXYWH(0.0f, o * 20.0f, list.Bounds.Width, 20.0f);
                            Result pick = Gui.HitArea("##opt" + o, row);
                            bool current = !add && string.Equals(options[o], Value.References[i], StringComparison.OrdinalIgnoreCase);
                            if (current || pick.Hovered())
                                list.Draw.RectFilled(row, current ? Style.Color(StyleColor.Selection) : Style.Color(StyleColor.ButtonHover), 2.0f);
                            list.Draw.Icon(Icon.Object, new Vector2(10.0f, row.min.y + 10.0f), 12.0f, Style.Color(StyleColor.TextDim));
                            list.Draw.Text(new Vector2(22.0f, KitGui.TextY(row.min.y, 20.0f)), Style.Color(StyleColor.Text), options[o]);
                            if (pick.Clicked())
                            {
                                if (add)
                                    Value.References.Add(options[o]);
                                else
                                    Value.References[i] = options[o];
                                changed = true;
                                Gui.ClosePopup();
                            }
                        }
                    }
                    else if (_picking == i)
                    {
                        _picking = -1;
                    }
                }
            }
            if (remove >= 0)
            {
                Value.References.RemoveAt(remove);
                changed = true;
            }
            return changed;
        }

        private bool DefineRows(float labelWidth)
        {
            bool changed = false;
            string label = $"Defines ({_defines.Count})";
            int remove = -1;
            for (int i = 0; i < _defines.Count; i++)
            {
                using (Gui.Horizontal(4.0f))
                {
                    KitGui.LabelCell("##l_def" + i, i == 0 ? label : string.Empty, labelWidth - 4.0f);
                    using (Gui.Font(FontStyle.Mono))
                        changed |= Gui.TextField("##def" + i, _defines[i], "SYMBOL", 0.0f);
                    using var canvas = Gui.Canvas("##def_rm" + i, new Vector2(20.0f, KitGui.Row));
                    if (KitGui.GlyphButton(canvas.Draw, "##def_rm_btn", Rect.FromXYWH(0.0f, 1.0f, 20.0f, 20.0f), KitGui.Minus, "Remove this define"))
                        remove = i;
                }
            }
            using (Gui.Horizontal(0.0f))
            {
                KitGui.LabelCell("##l_def_add", _defines.Count == 0 ? label : string.Empty, labelWidth);
                using var canvas = Gui.Canvas("##def_add", new Vector2(0.0f, KitGui.Row));
                if (_defines.Count == 0)
                    canvas.Draw.Text(new Vector2(2.0f, KitGui.TextY(0.0f, KitGui.Row)), Style.Color(StyleColor.TextDim), "None");
                if (KitGui.GlyphButton(canvas.Draw, "##def_add_btn", Rect.FromXYWH(canvas.Bounds.Width - 20.0f, 1.0f, 20.0f, 20.0f), KitGui.Plus, "Add a define"))
                {
                    _defines.Add(new TextBuffer(128) { Text = "NEW_DEFINE" });
                    changed = true;
                }
            }
            if (remove >= 0)
            {
                _defines.RemoveAt(remove);
                changed = true;
            }
            if (changed)
                Value.Defines = _defines.Select(d => d.Text.Trim()).Where(d => d.Length > 0).ToList();
            return changed;
        }
    }

    // Create Kit Folder: name, destination (a folder outside the project), optional mount, and the Editor and Runtime
    // .xgk foldouts; creates nothing until OK. Errors show under their fields after OK; the name's shows while typing.
    internal sealed class KitCreateDialog
    {
        private const string Id = "Create Kit Folder##kit_create";
        private const float Width = 520.0f;

        private readonly TextBuffer _name = new(64);
        private readonly TextBuffer _mount = new(256);
        private readonly KitAssemblyEditor _editor = new() { ShowPlatform = false };
        private readonly KitAssemblyEditor _runtime = new() { ShowPlatform = false, Open = false };
        private string _destination = string.Empty;
        private volatile string? _browsed;
        private bool _browsing;
        private bool _useEditor = true;
        private bool _useRuntime = true;
        private bool _user;
        private bool _useMount;
        private bool _showErrors;
        private bool _open;
        private bool _visible;
        private Dictionary<string, string> _errors = new();
        private string? _failed;

        public Action<string>? Created { get; set; }
        public string? HookName { get; set; }
        public bool? HookAnswer { get; set; }
        public bool IsOpen => _visible;
        // The last destination used; the Kits panel saves it.
        public string Destination { get; set; } = string.Empty;
        public string? HookDestination { get; set; }

        public void Open()
        {
            _name.Text = string.Empty;
            _mount.Text = AssetIndex.RootFolder + "/";
            _destination = Destination;
            _useEditor = _useRuntime = true;
            _useMount = false;
            _showErrors = false;
            _failed = null;
            _editor.Load(KitRules.DefaultAssembly("Kit", KitPlatform.Editor), true);
            _runtime.Load(KitRules.DefaultAssembly("Kit", KitPlatform.Runtime), true);
            _editor.Open = true;
            _runtime.Open = false;
            Follow();
            _open = true;
        }

        private void Follow()
        {
            string name = _name.Text.Trim();
            _editor.Follow(name);
            _runtime.Follow(name);
            _editor.KitAssemblies = () => KitService.Kits.Where(k => _user || !k.User).SelectMany(k => k.Assemblies).Where(a => !a.Native).Select(a => a.Assembly.Name)
                .Concat(_useRuntime ? new[] { _runtime.Value.Name } : Array.Empty<string>());
            _editor.IsEditorAssembly = IsEditorName;
            _runtime.KitAssemblies = () => KitService.Kits.Where(k => !k.User).SelectMany(k => k.Assemblies).Where(a => !a.Native && !a.Assembly.IsEditor).Select(a => a.Assembly.Name);
            _runtime.IsEditorAssembly = IsEditorName;
            Validate();
        }

        private bool IsEditorName(string name) =>
            (_useEditor && string.Equals(name, _editor.Value.Name, StringComparison.OrdinalIgnoreCase))
            || KitService.Kits.SelectMany(k => k.Assemblies).Any(a => a.Assembly.IsEditor && string.Equals(a.Assembly.Name, name, StringComparison.OrdinalIgnoreCase));

        public void OnGUI()
        {
            if (_open)
            {
                _open = false;
                Gui.OpenPopup(Id);
            }
            using var modal = Gui.Modal(Id, "Create Kit Folder", new Vector2(Width, 0.0f));
            _visible = modal.IsOpen;
            if (!modal.IsOpen)
                return;
            if (HookName is string hooked)
            {
                HookName = null;
                _name.Text = hooked;
                Follow();
            }
            bool changed = false;
            if (HookDestination is string hookedDestination)
            {
                HookDestination = null;
                _destination = hookedDestination;
                changed = true;
            }
            if (Interlocked.Exchange(ref _browsed, null) is string browsed)
            {
                _browsing = false;
                if (browsed.Length > 0)
                    _destination = browsed;
                changed = true;
            }
            float labelWidth = KitGui.LabelWidth(Gui.AvailableSize.x);
            using (var scroll = Gui.ScrollArea("##kit_create_body", new Vector2(Width - 16.0f, 470.0f)))
            {
                using (Gui.Horizontal(0.0f))
                {
                    KitGui.LabelCell("##l_name", "Kit Name", labelWidth);
                    Gui.Tooltip("Folder name and default assembly prefix");
                    if (Gui.TextField("##kit_name", _name, "xg.Kits.Weather", 0.0f))
                    {
                        Follow();
                        changed = true;
                    }
                }
                if (_errors.TryGetValue("name", out string? nameError) && (_showErrors || _name.Text.Trim().Length > 0))
                    Error("##e_name", nameError, labelWidth);
                changed |= DestinationRow(labelWidth);
                ErrorFor("destination", labelWidth);
                changed |= KitGui.AddForRow(labelWidth, ref _user, !_useRuntime);
                if (!_user)
                {
                    changed |= MountRow(labelWidth);
                    ErrorFor("mount", labelWidth);
                }

                Gui.Space(6.0f);
                using (var heading = Gui.Canvas("##asm_heading", new Vector2(0.0f, 18.0f)))
                    heading.Draw.Text(new Vector2(2.0f, 1.0f), Style.Color(StyleColor.TextDim), "Assemblies (.xgk)");
                changed |= AssemblyBlock("editor", "Editor Assembly", KitPlatform.Editor, _editor, ref _useEditor);
                changed |= AssemblyBlock("runtime", "Runtime Assembly", KitPlatform.Runtime, _runtime, ref _useRuntime);
                ErrorFor("assemblies", 0.0f);
                Gui.Space(6.0f);
                DrawPreview();
            }
            if (changed)
                Validate();
            if (_failed is not null)
                KitGui.Message("##kit_create_failed", _failed, KitGui.ErrorText, Icon.Error);
            bool commit = false;
            bool cancel = Gui.KeyPressed(Key.Escape, false) && !_browsing;
            float width = Gui.AvailableSize.x;
            using (var buttons = Gui.Canvas("##kit_create_buttons", new Vector2(width, 26.0f)))
            {
                cancel |= ToggleButton.Draw(buttons.Draw, "##kit_cancel", Rect.FromXYWH(width - 168.0f, 4.0f, 80.0f, 22.0f), Icon.None, null, "Cancel", null, null, false, true, ToggleDot.None).Clicked();
                commit |= ToggleButton.Draw(buttons.Draw, "##kit_ok", Rect.FromXYWH(width - 84.0f, 4.0f, 80.0f, 22.0f), Icon.None, null, "OK", null,
                    "Create the kit folder and add it to the Kits list", true, true, ToggleDot.None).Clicked();
            }
            commit |= Gui.KeyPressed(Key.Enter, false) && !_browsing;
            if (HookAnswer is bool answer)
            {
                HookAnswer = null;
                commit |= answer;
                cancel |= !answer;
                Debug.Log($"[Kits] Create dialog: {(_errors.Count == 0 ? "valid" : "errors: " + string.Join("; ", _errors.Select(e => $"{e.Key}={e.Value}")))}");
            }
            if (cancel)
            {
                Gui.ClosePopup();
                return;
            }
            if (!commit)
                return;
            _showErrors = true;
            Validate();
            if (_errors.Count > 0)
                return;
            string name = _name.Text.Trim();
            _failed = KitService.CreateFolderKit(name, Assemblies(), _destination, _useMount ? AssetIndex.Normalize(_mount.Text) : null, _user);
            if (_failed is not null)
                return;
            Destination = _destination;
            Gui.ClosePopup();
            Created?.Invoke(name);
        }

        private void Error(string id, string text, float indent)
        {
            using (Gui.Horizontal(0.0f))
            {
                if (indent > 0.0f)
                    Gui.Space(indent);
                using var canvas = Gui.Canvas(id, new Vector2(0.0f, 18.0f));
                canvas.Draw.Text(new Vector2(2.0f, 1.0f), KitGui.ErrorText, text);
            }
        }

        private void ErrorFor(string key, float indent)
        {
            if (_showErrors && _errors.TryGetValue(key, out string? text))
                Error("##e_" + key, text, indent);
        }

        private bool DestinationRow(float labelWidth)
        {
            using (Gui.Horizontal(0.0f))
            {
                KitGui.LabelCell("##l_dest", "Destination Folder", labelWidth);
                Gui.Tooltip("Folder on disk where the kit folder is created (outside the project)");
                using var canvas = Gui.Canvas("##dest", new Vector2(0.0f, KitGui.Row));
                Painter draw = canvas.Draw;
                Rect rect = Rect.FromXYWH(0.0f, 0.0f, canvas.Bounds.Width, KitGui.Row);
                Result hit = Gui.HitArea("##dest_hit", rect);
                KitGui.Well(draw, rect, hit.Hovered(), _browsing);
                draw.Icon(Icon.Folder, new Vector2(11.0f, 11.0f), 12.0f, Style.Color(StyleColor.IconObject));
                bool empty = _destination.Length == 0;
                using (Gui.Font(FontStyle.Mono))
                    draw.Text(new Vector2(22.0f, KitGui.TextY(0.0f, KitGui.Row)), empty ? Style.Color(StyleColor.TextDim) : Style.Color(StyleColor.Text),
                        empty ? "Choose a folder..." : KitGui.FitStart(_destination, rect.Width - 52.0f));
                draw.RectFilled(Rect.FromXYWH(rect.max.x - 22.0f, 1.0f, 21.0f, KitGui.Row - 2.0f), new Color32(50, 50, 50, 255), 2.0f);
                KitGui.Ellipsis(draw, new Vector2(rect.max.x - 11.0f, 11.0f), Style.Color(StyleColor.Text));
                if (!empty)
                    Gui.Tooltip(_destination);
                if (hit.Clicked() && !_browsing)
                {
                    _browsing = true;
                    FileDialog.OpenFolder(path => _browsed = path ?? string.Empty, _destination.Length > 0 ? _destination : null);
                }
            }
            return false;
        }

        private bool MountRow(float labelWidth)
        {
            bool changed = false;
            using (Gui.Horizontal(4.0f))
            {
                KitGui.LabelCell("##l_mount", "Mount in Assets", labelWidth - 4.0f);
                Gui.Tooltip("Also match kit paths against this Assets folder, so Assets files can override them");
                using (var box = Gui.Canvas("##mount_box", new Vector2(18.0f, KitGui.Row)))
                {
                    if (CheckBox(box.Draw, "##mount_hit", new Vector2(9.0f, 11.0f), _useMount))
                    {
                        _useMount = !_useMount;
                        changed = true;
                    }
                }
                if (_useMount)
                {
                    using (Gui.Font(FontStyle.Mono))
                        changed |= Gui.TextField("##mount", _mount, "Assets/", 0.0f);
                }
                else
                {
                    using var hint = Gui.Canvas("##mount_hint", new Vector2(0.0f, KitGui.Row));
                    hint.Draw.Text(new Vector2(2.0f, KitGui.TextY(0.0f, KitGui.Row)), Style.Color(StyleColor.TextDim), "Kit assets stay under Kits only");
                }
            }
            return changed;
        }

        // An 18 px check box drawn in a canvas around center; returns true when clicked.
        internal static bool CheckBox(Painter draw, string id, Vector2 center, bool on)
        {
            Rect rect = Rect.FromXYWH(center.x - 8.0f, center.y - 8.0f, 16.0f, 16.0f);
            Result hit = Gui.HitArea(id, rect);
            if (on)
            {
                draw.RectFilled(rect, Style.Color(StyleColor.Accent), 2.0f);
                KitGui.Check(draw, rect.Center, Style.Color(StyleColor.TextOnAccent));
            }
            else
            {
                KitGui.Well(draw, rect, hit.Hovered(), false);
            }
            return hit.Clicked();
        }

        private bool AssemblyBlock(string id, string title, KitPlatform platform, KitAssemblyEditor editor, ref bool use)
        {
            bool changed = false;
            using (var header = Gui.Canvas("##fo_" + id, new Vector2(0.0f, 26.0f)))
            {
                Painter draw = header.Draw;
                float width = header.Bounds.Width;
                Rect rect = Rect.FromXYWH(0.0f, 1.0f, width, 24.0f);
                Rect boxRect = Rect.FromXYWH(18.0f, 5.0f, 16.0f, 16.0f);
                Result hit = Gui.HitArea("##fo_hit_" + id, rect);
                draw.RectFilled(rect, hit.Hovered() ? Style.Color(StyleColor.PanelHeaderHover) : Style.Color(StyleColor.PanelHeaderBg), 3.0f);
                Color32 text = use ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim);
                KitGui.Chevron(draw, new Vector2(9.0f, 13.0f), use && editor.Open, text);
                bool toggled = CheckBox(draw, "##fo_on_" + id, boxRect.Center, use);
                draw.Icon(Icon.Puzzle, new Vector2(46.0f, 13.0f), 12.0f, Style.Color(StyleColor.TextDim));
                float x = 56.0f;
                using (Gui.Font(FontStyle.Bold))
                {
                    draw.Text(new Vector2(x, KitGui.TextY(1.0f, 24.0f)), text, title);
                    x += Gui.MeasureText(title).x + 6.0f;
                }
                using (Gui.Font(FontStyle.Mono))
                    draw.Text(new Vector2(x, KitGui.TextY(1.0f, 24.0f)), Style.Color(StyleColor.TextDim), KitGui.Fit(editor.Value.Name + KitAssembly.Extension, width - x - 30.0f));
                KitGui.Pill(draw, platform, width - 6.0f, 13.0f);
                if (toggled)
                {
                    use = !use;
                    changed = true;
                }
                else if (hit.Clicked() && use)
                {
                    editor.Open = !editor.Open;
                }
            }
            if (use && editor.Open)
            {
                using (Gui.Horizontal(0.0f))
                {
                    Gui.Space(6.0f);
                    using (Gui.Vertical())
                    {
                        Gui.Space(2.0f);
                        changed |= editor.OnGUI();
                        float labelWidth = KitGui.LabelWidth(Gui.AvailableSize.x);
                        ErrorFor(id + ".name", labelWidth);
                        ErrorFor(id + ".version", labelWidth);
                        ErrorFor(id + ".include", labelWidth);
                        ErrorFor(id + ".references", labelWidth);
                        Gui.Space(4.0f);
                    }
                    Gui.Space(6.0f);
                }
            }
            return changed;
        }

        private List<KitAssembly> Assemblies()
        {
            List<KitAssembly> list = new();
            if (_useEditor)
            {
                KitAssembly editor = _editor.Value.Clone();
                if (!_useRuntime)
                    editor.References.RemoveAll(r => string.Equals(r, _runtime.Value.Name, StringComparison.OrdinalIgnoreCase));
                list.Add(editor);
            }
            if (_useRuntime)
                list.Add(_runtime.Value.Clone());
            return list;
        }

        private void Validate()
        {
            Dictionary<string, string> errors = new();
            string name = _name.Text.Trim();
            if (name.Length == 0)
                errors["name"] = "Enter a kit name";
            else if (KitRules.ValidateKitName(name) is string format)
                errors["name"] = format;
            else if (KitService.Find(name) is not null)
                errors["name"] = "A kit with that name already exists";
            if (KitService.ValidateDestination(_destination, name) is string destination)
                errors["destination"] = destination;
            if (_useMount && !_user && !AssetIndex.Normalize(_mount.Text).StartsWith(AssetIndex.RootFolder, StringComparison.OrdinalIgnoreCase))
                errors["mount"] = "Choose a folder under Assets";
            if (!_useEditor && !_useRuntime)
                errors["assemblies"] = "Choose at least one assembly";
            foreach ((string key, KitAssemblyEditor editor, bool use) in new[] { ("editor", _editor, _useEditor), ("runtime", _runtime, _useRuntime) })
            {
                if (!use)
                    continue;
                if (KitRules.ValidateAssemblyName(editor.Value.Name) is not null)
                    errors[key + ".name"] = "Use letters, digits, dots and underscores";
                if (KitRules.ValidateIncludeFolder(editor.Value.IncludeFolder) is not null)
                    errors[key + ".include"] = "Use a folder inside the kit";
                if (editor.Value.Version.Length > 0 && !KitRules.IsVersion(editor.Value.Version))
                    errors[key + ".version"] = "Use major.minor.patch, like 1.0.0";
            }
            if (_useEditor && _useRuntime && string.Equals(KitRules.NormalizeFolder(_editor.Value.IncludeFolder), KitRules.NormalizeFolder(_runtime.Value.IncludeFolder), StringComparison.OrdinalIgnoreCase))
                errors["runtime.include"] = "Each assembly needs its own folder";
            if (_useRuntime && _runtime.HasRuntimeEditorReference)
                errors["runtime.references"] = "A runtime assembly can't reference editor assemblies";
            if (_useEditor && _useRuntime && string.Equals(_editor.Value.Name, _runtime.Value.Name, StringComparison.OrdinalIgnoreCase))
                errors["runtime.name"] = "Each assembly needs its own name";
            _errors = errors;
        }

        private void DrawPreview()
        {
            string destination = _destination.Length > 0 ? _destination.Replace('\\', '/').TrimEnd('/') : "<Destination>";
            string root = destination + "/" + (_name.Text.Trim().Length > 0 ? _name.Text.Trim() : "<Kit Name>") + "/";
            List<(int Depth, Icon Icon, Color32 Color, string Text, KitPlatform? Pill)> lines = new()
            {
                (0, Icon.Folder, KitGui.FolderColor, KitGui.FitStart(root, Width - 60.0f), null),
            };
            foreach (KitAssembly assembly in Assemblies())
            {
                string folder = KitRules.NormalizeFolder(assembly.IncludeFolder);
                if (folder.Length > 0)
                    lines.Add((1, Icon.Folder, Style.Color(StyleColor.IconObject), folder + "/", null));
                lines.Add((folder.Length > 0 ? 2 : 1, Icon.Puzzle, Style.Color(StyleColor.TextDim), assembly.Name + KitAssembly.Extension, assembly.Platform));
            }
            using var canvas = Gui.Canvas("##kit_create_preview", new Vector2(0.0f, lines.Count * 18.0f + 26.0f));
            Rect bounds = canvas.Bounds;
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, bounds.Width, bounds.Height), new Color32(29, 29, 29, 255), 3.0f);
            draw.Text(new Vector2(8.0f, 4.0f), Style.Color(StyleColor.TextDim), "Creates");
            for (int i = 0; i < lines.Count; i++)
            {
                float x = 8.0f + lines[i].Depth * 14.0f;
                float y = 22.0f + i * 18.0f;
                draw.Icon(lines[i].Icon, new Vector2(x + 6.0f, y + 9.0f), 12.0f, lines[i].Color);
                using (Gui.Font(FontStyle.Mono))
                {
                    draw.Text(new Vector2(x + 16.0f, y + 1.0f), Style.Color(StyleColor.Text), lines[i].Text);
                    if (lines[i].Pill is KitPlatform pill)
                        KitGui.Pill(draw, pill, x + 16.0f + Gui.MeasureText(lines[i].Text).x + 22.0f, y + 9.0f);
                }
            }
        }
    }

    // From Folder...: a folder outside the project with .xgk files. Shows the .xgk files found; Add links the folder as
    // a kit named after it, in place (nothing is copied).
    internal sealed class KitFolderDialog
    {
        private const string Id = "Add Kit Folder##kit_folder";

        private KitService.FolderKitInfo? _info;
        private bool _user;
        // Test hook: true = Me, false = This Project.
        public bool? HookUser { get; set; }
        private bool _open;
        private string? _error;

        public Action<string>? Added { get; set; }
        public bool? HookAnswer { get; set; }

        public void Open(string folder)
        {
            _info = KitService.InspectFolder(folder);
            _user = false;
            _error = null;
            _open = true;
            Debug.Log($"[Kits] Inspected the folder {_info.Folder}: kit {_info.Manifest?.Name}, {_info.Assemblies.Count} .xgk file(s)" +
                $"{(_info.Assemblies.Count > 0 ? " (" + string.Join(", ", _info.Assemblies.Select(a => a.Path)) + ")" : string.Empty)}{(_info.Error is not null ? ", " + _info.Error : string.Empty)}");
        }

        public void OnGUI()
        {
            if (_open)
            {
                _open = false;
                Gui.OpenPopup(Id);
            }
            using var modal = Gui.Modal(Id, "Add Kit Folder", new Vector2(560.0f, 0.0f));
            if (!modal.IsOpen || _info is not { } info)
                return;
            Gui.PropertyLabel("Folder", info.Folder);
            if (info.Manifest is { } manifest)
                Gui.PropertyLabel("Kit", manifest.Name + (manifest.Version.Length > 0 ? " " + manifest.Version : string.Empty));
            float rowsHeight = MathF.Max(1, info.Assemblies.Count + info.Unreadable.Count) * 22.0f;
            using (var list = Gui.Canvas("##kit_folder_assemblies", new Vector2(0.0f, rowsHeight)))
            {
                Painter draw = list.Draw;
                float rowWidth = list.Bounds.Width;
                if (info.Assemblies.Count + info.Unreadable.Count == 0)
                    draw.Text(new Vector2(8.0f, KitGui.TextY(0.0f, 22.0f)), Style.Color(StyleColor.TextDim), "No .xgk files found");
                int row = 0;
                foreach ((string path, KitAssembly assembly) in info.Assemblies)
                {
                    float y = row * 22.0f;
                    if (row++ % 2 == 1)
                        draw.RectFilled(Rect.FromXYWH(0.0f, y, rowWidth, 22.0f), new Color32(255, 255, 255, 6));
                    draw.Icon(Icon.Puzzle, new Vector2(14.0f, y + 11.0f), 12.0f, Style.Color(StyleColor.TextDim));
                    using (Gui.Font(FontStyle.Mono))
                        draw.Text(new Vector2(26.0f, KitGui.TextY(y, 22.0f)), Style.Color(StyleColor.Text), KitGui.Fit(path, rowWidth - 80.0f));
                    KitGui.Pill(draw, assembly.Platform, rowWidth - 6.0f, y + 11.0f);
                }
                foreach (string unreadable in info.Unreadable)
                {
                    float y = row++ * 22.0f;
                    draw.Icon(Icon.Warning, new Vector2(14.0f, y + 11.0f), 12.0f, Style.Color(StyleColor.IconWarning));
                    draw.Text(new Vector2(26.0f, KitGui.TextY(y, 22.0f)), Style.Color(StyleColor.IconWarning), KitGui.Fit(unreadable, rowWidth - 30.0f));
                }
            }
            if (HookUser is bool hooked)
            {
                HookUser = null;
                _user = hooked;
            }
            if (info.Error is null)
            {
                KitGui.AddForRow(KitGui.LabelWidth(Gui.AvailableSize.x), ref _user, info.Assemblies.All(a => a.Assembly.IsEditor));
                Gui.PropertyLabel("Adds", _user ? "The folder in place, for you in every project; nothing is copied" : "The folder in place, linked to this project; nothing is copied");
            }
            string? problem = _error ?? info.Error;
            if (problem is not null)
            {
                using var canvas = Gui.Canvas("##kit_folder_error", new Vector2(0.0f, 18.0f));
                canvas.Draw.Icon(Icon.Warning, new Vector2(7.0f, 9.0f), 12.0f, Style.Color(StyleColor.IconWarning));
                canvas.Draw.Text(new Vector2(18.0f, 2.0f), Style.Color(StyleColor.IconWarning), problem);
            }
            bool commit = false;
            bool cancel = Gui.KeyPressed(Key.Escape, false);
            float width = Gui.AvailableSize.x;
            using (var buttons = Gui.Canvas("##kit_folder_buttons", new Vector2(width, 22.0f)))
            {
                cancel |= ToggleButton.Draw(buttons.Draw, "##kit_fcancel", Rect.FromXYWH(width - 184.0f, 0.0f, 90.0f, 22.0f), Icon.None, null, "Cancel", null, null, false, true, ToggleDot.None).Clicked();
                commit |= ToggleButton.Draw(buttons.Draw, "##kit_fok", Rect.FromXYWH(width - 90.0f, 0.0f, 90.0f, 22.0f), Icon.None, null, "Add", null,
                    problem, problem is null, problem is null, ToggleDot.None).Clicked();
            }
            if (HookAnswer is bool answer)
            {
                HookAnswer = null;
                commit |= answer;
                cancel |= !answer;
            }
            if (cancel)
            {
                Gui.ClosePopup();
                return;
            }
            if (!commit || problem is not null)
                return;
            _error = KitService.AddFolderKit(info, _user);
            if (_error is null)
            {
                Gui.ClosePopup();
                Added?.Invoke(info.Manifest!.Name);
            }
        }
    }

    // Add Kit from DLL: the file, what detection found (a step per check), the kit's name, kind and platform (prefilled
    // when detected, "Choose..." otherwise) and whether it attaches a script module. Adds nothing until Add Kit.
    internal sealed class KitImportDialog
    {
        private const string Id = "Add Kit from DLL##kit_import";
        private static readonly string[] _detected = { "Editor", "Runtime" };
        private static readonly string[] _undetected = { "Choose...", "Editor", "Runtime" };

        private KitDllInfo? _info;
        private List<(int State, string Text)> _steps = new();
        private string _name = string.Empty;
        private int _platform;
        private bool _user;
        private bool _inPlace;
        private bool _open;
        private string? _error;

        public Action<string>? Imported { get; set; }
        // Test hook: true = Me, false = This Project.
        public bool? HookUser { get; set; }
        public bool HookCopy { get; set; }
        public bool? HookAnswer { get; set; }

        private bool Detected => _info is { PlatformSource: not "ask" };

        public void Open(string path)
        {
            _info = KitDetect.Inspect(path);
            _name = KitService.KitIdFor(_info);
            _platform = Detected ? (_info.Platform == KitPlatform.Editor ? 0 : 1) : 0;
            _user = Detected && _info.Platform == KitPlatform.Editor;
            _inPlace = _user;
            _error = _info.Error;
            _steps = Steps(_info);
            _open = true;
            Debug.Log($"[Kits] Inspected {Path.GetFileName(path)}: {(_info.Managed ? "managed" : "native")}, platform {_info.Platform} from {_info.PlatformSource}" +
                $"{(_info.ScriptModule ? ", script module" : string.Empty)}{(_info.Assets is { } a ? $", {a.Files.Count} embedded asset(s)" : string.Empty)}");
        }

        // 1 = found (green check), 0 = not found (grey minus), 2 = warning.
        private static List<(int, string)> Steps(KitDllInfo info)
        {
            List<(int, string)> steps = new();
            if (info.Error is string error)
            {
                steps.Add((2, error));
                return steps;
            }
            if (info.Managed)
            {
                if (info.Manifest is { } dll)
                    steps.Add((1, $"Assembly {dll.Name} {dll.Version}{(dll.Description.Length > 0 ? ": " + dll.Description : string.Empty)}"));
                steps.Add(info.Assets is { } assets ? (1, $"Embedded assets: {assets.Files.Count}") : (0, "No embedded assets"));
                KitPlatform? fromReferences = KitDetect.PlatformFromReferences(info.References);
                steps.Add(fromReferences switch
                {
                    KitPlatform.Editor => (1, "References xgEditorKit.Managed, so Editor"),
                    KitPlatform.Runtime => (1, "References only xgSharedKit.Managed"),
                    _ => (0, "References no engine assembly"),
                });
                steps.Add(info.ScriptModule ? (1, "Script module type: ScriptEntry") : (0, "No script module type"));
            }
            else
            {
                string sidecar = Path.GetFileName(KitDetect.SidecarOf(info.Path));
                steps.Add(info.Manifest is { } manifest ? (1, $"{sidecar} next to it: platform {manifest.Platform.ToString().ToLowerInvariant()}") : (0, $"No {sidecar} next to it"));
                steps.Add(info.ScriptModule ? (1, $"Exports {KitDetect.NativeScriptModuleExport}") : (0, $"No {KitDetect.NativeScriptModuleExport} export"));
            }
            if (info.PlatformSource == "ask")
                steps.Add((2, "Platform can't be detected. Choose one below."));
            if (info.Warning is string warning)
                steps.Add((2, warning));
            return steps;
        }

        public static string HowDetected(string source) => source switch
        {
            "manifest" => "From the embedded asset list",
            "sidecar" => "From the .xgk next to it",
            "references" => "From references",
            _ => "Set on import",
        };

        public void OnGUI()
        {
            if (_open)
            {
                _open = false;
                Gui.OpenPopup(Id);
            }
            using var modal = Gui.Modal(Id, "Add Kit from DLL", new Vector2(520.0f, 0.0f));
            if (!modal.IsOpen || _info is not { } info)
                return;
            float labelWidth = KitGui.LabelWidth(Gui.AvailableSize.x);
            using (Gui.Horizontal(0.0f))
            {
                KitGui.LabelCell("##l_file", "File", labelWidth);
                using var canvas = Gui.Canvas("##file", new Vector2(0.0f, KitGui.Row));
                Rect rect = Rect.FromXYWH(0.0f, 0.0f, canvas.Bounds.Width, KitGui.Row);
                KitGui.Well(canvas.Draw, rect, false, false);
                canvas.Draw.Icon(Icon.Code, new Vector2(11.0f, 11.0f), 12.0f, KitGui.DllColor);
                using (Gui.Font(FontStyle.Mono))
                    canvas.Draw.Text(new Vector2(22.0f, KitGui.TextY(0.0f, KitGui.Row)), Style.Color(StyleColor.Text), KitGui.Fit(info.Path.Replace('\\', '/'), rect.Width - 28.0f));
                Gui.Tooltip(info.Path);
            }
            Gui.Space(4.0f);
            using (var steps = Gui.Canvas("##steps", new Vector2(0.0f, 20.0f + _steps.Count * 20.0f)))
            {
                Painter draw = steps.Draw;
                draw.Text(new Vector2(0.0f, 1.0f), Style.Color(StyleColor.TextDim), "Detection");
                for (int i = 0; i < _steps.Count; i++)
                {
                    float y = 20.0f + i * 20.0f;
                    if (i % 2 == 1)
                        draw.RectFilled(Rect.FromXYWH(0.0f, y, steps.Bounds.Width, 20.0f), new Color32(255, 255, 255, 6));
                    (int state, string text) = _steps[i];
                    Color32 color = state switch { 1 => KitGui.OkColor, 2 => KitGui.WarnColor, _ => KitGui.PausedColor };
                    Vector2 c = new(10.0f, y + 10.0f);
                    if (state == 1)
                        KitGui.Check(draw, c, color);
                    else if (state == 2)
                        draw.Icon(Icon.Warning, c, 12.0f, color);
                    else
                        KitGui.Minus(draw, c, color);
                    draw.Text(new Vector2(22.0f, KitGui.TextY(y, 20.0f)), color, KitGui.Fit(text, steps.Bounds.Width - 26.0f));
                }
            }
            Gui.Space(4.0f);
            Gui.PropertyLabel("Name", _name);
            using (Gui.Horizontal(0.0f))
            {
                KitGui.LabelCell("##l_kind", "Kind", labelWidth);
                using var canvas = Gui.Canvas("##kind", new Vector2(0.0f, KitGui.Row));
                string kind = info.Managed ? "Managed" : "Native";
                canvas.Draw.Text(new Vector2(2.0f, KitGui.TextY(0.0f, KitGui.Row)), Style.Color(StyleColor.Text), kind);
                KitGui.Chip(canvas.Draw, info.Managed ? "Loaded dynamically" : "Copied only", Gui.MeasureText(kind).x + 10.0f, 11.0f);
            }
            int platform = _platform;
            if (Gui.Combo("Platform", ref platform, Detected ? _detected : _undetected))
            {
                _platform = platform;
                if (_error == "Choose a platform first")
                    _error = null;
            }
            KitPlatform? chosen = Chosen();
            if (HookUser is bool hooked)
            {
                HookUser = null;
                _user = hooked;
                _inPlace = hooked && !HookCopy;
            }
            if (KitGui.AddForRow(labelWidth, ref _user, chosen == KitPlatform.Editor))
            {
                _inPlace = _user;
                _error = null;
            }
            _inPlace &= _user;
            KitGui.ChoiceRow("load_from", "Load From", labelWidth, ref _inPlace,
                (_user ? "Copy" : "Library Copy", _user ? "Copy the DLL into your kit folder" : "Copy the DLL into the project's Library folder", true),
                ("Use in Place", _user ? "Load the DLL from where it is, so a new build of it is used the next time" : "The path is only valid on this computer, so a project kit is copied", _user));
            if (chosen is not null)
                Gui.PropertyLabel("Detected", Detected && chosen == info.Platform ? HowDetected(info.PlatformSource) : HowDetected("ask"));
            Gui.PropertyLabel("Script Module", info.ScriptModule ? "Yes, attach on activate" : "No");
            if (_error is not null)
                KitGui.Message("##import_error", _error, KitGui.ErrorText, Icon.Error);
            bool commit = false;
            bool cancel = Gui.KeyPressed(Key.Escape, false);
            float width = Gui.AvailableSize.x;
            using (var buttons = Gui.Canvas("##kit_import_buttons", new Vector2(width, 26.0f)))
            {
                cancel |= ToggleButton.Draw(buttons.Draw, "##kit_icancel", Rect.FromXYWH(width - 178.0f, 4.0f, 80.0f, 22.0f), Icon.None, null, "Cancel", null, null, false, true, ToggleDot.None).Clicked();
                commit |= ToggleButton.Draw(buttons.Draw, "##kit_iok", Rect.FromXYWH(width - 94.0f, 4.0f, 90.0f, 22.0f), Icon.None, null, "Add Kit", null,
                    _inPlace ? "Add the kit without copying it" : "Copy the DLL and add the kit", true, info.Error is null, ToggleDot.None).Clicked();
            }
            if (HookAnswer is bool answer)
            {
                HookAnswer = null;
                commit |= answer;
                cancel |= !answer;
            }
            if (cancel)
            {
                Gui.ClosePopup();
                return;
            }
            if (!commit || info.Error is not null)
                return;
            if (chosen is not KitPlatform picked)
            {
                _error = "Choose a platform first";
                return;
            }
            if (KitService.Find(_name) is Kit existing && existing.Entry.Files.Any(f => string.Equals(f.Name, Path.GetFileName(info.Path), StringComparison.OrdinalIgnoreCase)))
            {
                _error = "This kit is already added";
                return;
            }
            _error = KitService.ImportDll(info, picked, true, KitRules.DefaultParent(picked, info.References), _name, _user, _inPlace);
            if (_error is null)
            {
                Gui.ClosePopup();
                Imported?.Invoke(_name);
            }
        }

        private KitPlatform? Chosen() => Detected
            ? (_platform == 0 ? KitPlatform.Editor : KitPlatform.Runtime)
            : _platform switch { 1 => KitPlatform.Editor, 2 => KitPlatform.Runtime, _ => null };
    }
}
