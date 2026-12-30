// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The user's and the project's kits. Left: search, the icon-only + menu, filters and the User Editor Kits (in every
    // project), Editor Kits and Runtime Kits groups. Right:
    // the selected kit's header (Active, remove) over Inspector-style side tabs whose sections depend on the kit's
    // source. Settings edits (Active, platform, script module, .xgk files) wait for Apply in the footer; asset copies
    // and conflict choices act at once.
    [PanelTool("Kits", Icon = "Puzzle", Unique = true, Priority = 35, Tooltip = "Folder and DLL kits of the project, and your own")]
    public sealed class KitsPanel : Panel, IPanelTool, IPersistentPanel, IUndoDraft
    {
        private const float RowHeight = 24.0f;
        private const float SubRowHeight = 22.0f;
        private const float GroupHeight = 24.0f;
        private const float BannerHeight = 30.0f;
        private const float FooterHeight = 30.0f;
        private const float HeaderHeight = 48.0f;
        private const float MinList = 220.0f;
        private const float MinDetails = 300.0f;

        private enum Group { User, Editor, Runtime }
        private enum Filter { All, User, Editor, Runtime, Conflicts, Errors }

        private static readonly string[] _parents = { "game.kernel", "editor.kernel", "editor", "game.project" };
        private static readonly string[] _platforms = { "Editor", "Runtime" };

        private sealed class Draft
        {
            public bool? Enabled;
            public KitPlatform? Platform;
            public bool? Attach;
            public string? Parent;
            public bool Assembly;
            public bool Any => Enabled is not null || Platform is not null || Attach is not null || Parent is not null || Assembly;
        }

        private sealed record Section(string Id, Icon Icon, string Tooltip, Color32? Dot, Action Draw);

        private readonly TextBuffer _search = new(128);
        private readonly KitCreateDialog _create = new();
        private readonly KitImportDialog _import = new();
        private readonly KitFolderDialog _folder = new();
        private readonly Dictionary<string, Draft> _drafts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (int Version, List<KitAssemblyEditor> Editors)> _editors = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<SideTab> _tabs = new();
        private string? _selected;
        private string _tab = "all";
        private Filter _filter;
        private float _listWidth = 346.0f;
        private readonly HashSet<Group> _folded = new();
        private bool _plusOpen;
        private bool _hookMenu;
        private string? _assetSelected;
        private string? _switchPath;
        private string? _comparePath;
        private bool _openSwitch;
        private bool _openCompare;
        private string? _status;
        private int _hookFrame;
        private string? _hook;

        public KitsPanel()
        {
            _create.Created = id => Select(id, "xgk");
            _import.Imported = id => Select(id, "all");
            _folder.Added = id => Select(id, "all");
            UndoDrafts.Add(this);
        }

        public override string Title => "Kits";
        public override string? MenuPath => "General/Kits";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Puzzle;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public string? SelectedKit => _selected;
        public bool IsDirty => _drafts.Values.Any(d => d.Any);

        public JsonObject? SaveState() => new()
        {
            ["selected"] = _selected,
            ["tab"] = _tab,
            ["filter"] = _filter.ToString(),
            ["listWidth"] = MathF.Round(_listWidth),
            ["userFolded"] = _folded.Contains(Group.User),
            ["editorFolded"] = _folded.Contains(Group.Editor),
            ["runtimeFolded"] = _folded.Contains(Group.Runtime),
            ["createDestination"] = _create.Destination,
        };

        public void LoadState(JsonObject state)
        {
            _selected = LayoutState.Text(state, "selected");
            _tab = LayoutState.Text(state, "tab") ?? "all";
            _filter = Enum.TryParse(LayoutState.Text(state, "filter"), out Filter filter) ? filter : Filter.All;
            _listWidth = LayoutState.Number(state, "listWidth", _listWidth);
            _folded.Clear();
            foreach ((Group group, string key) in new[] { (Group.User, "userFolded"), (Group.Editor, "editorFolded"), (Group.Runtime, "runtimeFolded") })
                if (state[key] is JsonValue value && value.TryGetValue(out bool folded) && folded)
                    _folded.Add(group);
            _create.Destination = LayoutState.Text(state, "createDestination") ?? string.Empty;
        }

        public void Select(string id) => Select(id, "all");

        public void Select(string id, string tab)
        {
            if (!string.Equals(_selected, id, StringComparison.OrdinalIgnoreCase))
                _assetSelected = null;
            _selected = id;
            _tab = tab;
        }

        public void OpenCreate() => _create.Open();

        public void OpenImport(string path) => _import.Open(path);

        public void BrowseFolder() => FileDialog.OpenFolder(path =>
        {
            if (!string.IsNullOrEmpty(path))
                _folder.Open(path);
        });

        public void BrowseDll() => FileDialog.OpenFile(path =>
        {
            if (!string.IsNullOrEmpty(path))
                _import.Open(path);
        }, "DLL kits", "dll");

        protected override void OnGUI()
        {
            TickHook();
            if (!KitService.IsOpen)
            {
                Gui.Label("Open a project to manage its kits.");
                return;
            }
            Vector2 avail = Gui.AvailableSize;
            int conflicts = KitService.ConflictCount;
            float body = MathF.Max(avail.y - FooterHeight - (conflicts > 0 ? BannerHeight : 0.0f) - 4.0f, 120.0f);
            if (conflicts > 0)
                DrawBanner(conflicts, avail.x);
            float listWidth = Math.Clamp(_listWidth, MinList, Math.Max(MinList, avail.x - MinDetails));
            using (Gui.ScrollArea("##kits_body", new Vector2(avail.x, body), ScrollAreaFlags.NoScrollbars))
            using (Gui.Horizontal(0.0f))
            {
                using (Gui.Vertical())
                    DrawList(new Vector2(listWidth, body));
                if (Gui.SplitterVertical("##kits_split", ref listWidth, MinList, Math.Max(MinList, avail.x - MinDetails)))
                    _listWidth = listWidth;
                using (Gui.Vertical())
                    DrawDetails(body);
            }
            DrawFooter(avail.x);
            _create.OnGUI();
            _import.OnGUI();
            _folder.OnGUI();
            DrawSwitchDialog();
            DrawCompareDialog();
        }

        // ------------------------------------------------------------
        // Banner and footer
        // ------------------------------------------------------------

        private void DrawBanner(int conflicts, float width)
        {
            using var canvas = Gui.Canvas("##kits_banner", new Vector2(width, BannerHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, BannerHeight), new Color32(70, 56, 28, 255));
            draw.Line(new Vector2(0.0f, BannerHeight - 0.5f), new Vector2(width, BannerHeight - 0.5f), new Color32(110, 85, 35, 255));
            draw.Icon(Icon.Warning, new Vector2(16.0f, BannerHeight * 0.5f), 13.0f, KitGui.WarnColor);
            draw.Text(new Vector2(30.0f, KitGui.TextY(0.0f, BannerHeight)), KitGui.WarnColor,
                $"{conflicts} kit file{(conflicts == 1 ? string.Empty : "s")} conflict with Assets. Assets files win.");
            if (ToggleButton.Draw(draw, "##kits_show_conflicts", Rect.FromXYWH(width - 128.0f, 4.0f, 120.0f, 22.0f), Icon.None, null, "Show Conflicts", null,
                "List the kits with conflicts and show their Conflicts tab", false, true, ToggleDot.None).Clicked())
                ShowConflicts();
        }

        private void ShowConflicts()
        {
            _filter = Filter.Conflicts;
            if (KitService.Kits.FirstOrDefault(k => KitService.ConflictRows(k).Count > 0) is Kit kit)
                Select(kit.Id, "conf");
        }

        private void DrawFooter(float width)
        {
            using var canvas = Gui.Canvas("##kits_footer", new Vector2(width, FooterHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, FooterHeight), Style.Color(StyleColor.ToolbarBg));
            draw.Line(new Vector2(0.0f, 0.5f), new Vector2(width, 0.5f), Style.Color(StyleColor.Border));
            IReadOnlyList<Kit> kits = KitService.Kits;
            int user = kits.Count(k => k.User);
            int editor = kits.Count(k => InGroup(k, Group.Editor));
            int runtime = kits.Count(k => InGroup(k, Group.Runtime));
            string summary = $"{kits.Count} kit{(kits.Count == 1 ? string.Empty : "s")} · {user} user, {editor} editor, {runtime} runtime";
            draw.Text(new Vector2(10.0f, KitGui.TextY(0.0f, FooterHeight)), Style.Color(StyleColor.TextDim), summary);
            bool dirty = IsDirty;
            float right = width - 6.0f;
            if (ToggleButton.Draw(draw, "##kits_apply", Rect.FromXYWH(right - 70.0f, 4.0f, 70.0f, 22.0f), Icon.None, null, "Apply", null,
                dirty ? "Save the kit settings and rebuild" : "No changes", dirty, dirty, ToggleDot.None).Clicked())
                Apply();
            right -= 74.0f;
            if (ToggleButton.Draw(draw, "##kits_revert", Rect.FromXYWH(right - 70.0f, 4.0f, 70.0f, 22.0f), Icon.None, null, "Revert", null,
                dirty ? "Drop the changes" : "No changes", false, dirty, ToggleDot.None).Clicked())
                Revert();
            right -= 74.0f;
            if (dirty)
            {
                KitGui.Dot(draw, new Vector2(right - 6.0f, FooterHeight * 0.5f), KitGui.WarnColor);
                right -= 14.0f;
            }
            if (ToggleButton.Draw(draw, "##kits_refresh", Rect.FromXYWH(right - 26.0f, 4.0f, 26.0f, 22.0f), Icon.Rotate, null, null, null,
                "Reread the kits from disk", false, true, ToggleDot.None).Clicked())
            {
                KitService.Reload(false);
                _editors.Clear();
            }
            right -= 30.0f;
            float statusX = 22.0f + Gui.MeasureText(summary).x;
            if (_status is not null && right - statusX > 40.0f)
                draw.Text(new Vector2(statusX, KitGui.TextY(0.0f, FooterHeight)), Style.Color(StyleColor.Text), KitGui.Fit(_status, right - statusX));
        }

        // ------------------------------------------------------------
        // Pending settings
        // ------------------------------------------------------------

        private Draft DraftOf(Kit kit)
        {
            if (!_drafts.TryGetValue(kit.Id, out Draft? draft))
                _drafts[kit.Id] = draft = new Draft();
            return draft;
        }

        private bool EnabledOf(Kit kit) => _drafts.TryGetValue(kit.Id, out Draft? d) && d.Enabled is bool e ? e : kit.Enabled;

        private KitPlatform PlatformOf(Kit kit) => _drafts.TryGetValue(kit.Id, out Draft? d) && d.Platform is KitPlatform p ? p : kit.Platform;

        private int _undoVersion = -1;

        string IUndoDraft.UndoName => "Kits";
        string IUndoDraft.UndoKind => "Kits";

        // What every kit is set to, edits included, so applying them changes nothing here. Kits changed by something else
        // are taken as they are.
        string? IUndoDraft.CaptureUndo()
        {
            if (_undoVersion != KitService.Version)
            {
                _undoVersion = KitService.Version;
                UndoDrafts.Settle(this);
            }
            JsonObject state = new();
            foreach (Kit kit in KitService.Kits)
            {
                Draft? draft = _drafts.GetValueOrDefault(kit.Id);
                IEnumerable<KitAssembly> assemblies = draft is { Assembly: true } ? EditorsFor(kit).Select(e => e.Value) : kit.Assemblies.Select(a => a.Assembly);
                JsonObject item = new()
                {
                    ["enabled"] = EnabledOf(kit),
                    ["platform"] = PlatformOf(kit).ToString(),
                    ["assemblies"] = new JsonArray(assemblies.Select(a => JsonNode.Parse(KitJSON.Serialize(a))).ToArray()),
                };
                if (kit.Entry.ScriptModule is { } module)
                {
                    item["attach"] = draft?.Attach ?? module.Attach;
                    item["parent"] = draft?.Parent ?? module.Parent;
                }
                state[kit.Id] = item;
            }
            return state.ToJsonString();
        }

        void IUndoDraft.RestoreUndo(string text)
        {
            JsonObject state = JsonNode.Parse(text)!.AsObject();
            foreach (Kit kit in KitService.Kits)
            {
                if (state[kit.Id] is not JsonObject item)
                    continue;
                bool enabled = item["enabled"]!.GetValue<bool>();
                KitPlatform platform = Enum.Parse<KitPlatform>(item["platform"]!.GetValue<string>());
                Draft draft = new() { Enabled = enabled == kit.Enabled ? null : enabled, Platform = platform == kit.Platform ? null : platform };
                if (kit.Entry.ScriptModule is { } module && item["attach"] is { } attach)
                {
                    draft.Attach = attach.GetValue<bool>() == module.Attach ? null : attach.GetValue<bool>();
                    draft.Parent = item["parent"]!.GetValue<string>() is var parent && parent == module.Parent ? null : parent;
                }
                KitAssembly[] assemblies = item["assemblies"]!.AsArray().Select(a => KitAssembly.Parse(a!.ToJsonString())).ToArray();
                draft.Assembly = assemblies.Length == kit.Assemblies.Count
                    && assemblies.Where((a, i) => KitJSON.Serialize(a) != KitJSON.Serialize(kit.Assemblies[i].Assembly)).Any();
                _editors.Remove(kit.Id);
                _drafts.Remove(kit.Id);
                if (draft.Any)
                    _drafts[kit.Id] = draft;
                if (!draft.Assembly)
                    continue;
                List<KitAssemblyEditor> editors = EditorsFor(kit);
                for (int i = 0; i < editors.Count; i++)
                {
                    assemblies[i].IncludeFolder = kit.Assemblies[i].Assembly.IncludeFolder;
                    editors[i].Load(assemblies[i]);
                }
            }
            _status = null;
        }

        string? IUndoDraft.DescribeUndo(string before, string after)
        {
            JsonObject was = JsonNode.Parse(before)!.AsObject(), now = JsonNode.Parse(after)!.AsObject();
            string[] changed = now.Where(k => !JsonNode.DeepEquals(k.Value, was[k.Key])).Select(k => k.Key).ToArray();
            if (changed.Length != 1 || KitService.Find(changed[0]) is not { } kit || was[changed[0]] is not JsonObject old)
                return "Edit Kits";
            bool on = now[changed[0]]!["enabled"]!.GetValue<bool>();
            return on != old["enabled"]!.GetValue<bool>() ? $"{(on ? "Enable" : "Disable")} {kit.Name}" : $"Edit Kit {kit.Name}";
        }

        private void Revert()
        {
            _drafts.Clear();
            _editors.Clear();
            _status = null;
        }

        internal void Apply()
        {
            foreach ((string id, Draft draft) in _drafts)
            {
                if (!draft.Assembly || KitService.Find(id) is not Kit kit)
                    continue;
                List<string> errors = KitRules.ValidateAssemblies(EditorsFor(kit).Select(e => e.Value).ToList());
                if (errors.Count > 0)
                {
                    _status = $"{kit.Name}: {errors[0]}";
                    Select(kit.Id, "xgk");
                    return;
                }
            }
            bool xgk = false;
            KitService.Batch(() =>
            {
                foreach ((string id, Draft draft) in _drafts.ToList())
                {
                    if (KitService.Find(id) is not Kit kit)
                        continue;
                    if (draft.Assembly)
                    {
                        List<KitAssemblyEditor> editors = EditorsFor(kit);
                        for (int i = 0; i < editors.Count && i < kit.Assemblies.Count; i++)
                            editors[i].Value.Write(kit.Assemblies[i].File);
                        Debug.Log($"[Kits] Saved the assemblies of {kit.Id}");
                        xgk = true;
                    }
                    if (draft.Platform is KitPlatform platform)
                        KitService.SetPlatform(kit, platform);
                    if (draft.Attach is bool attach)
                        KitService.SetModuleAttached(kit, attach);
                    if (draft.Parent is string parent)
                        KitService.SetModuleParent(kit, parent);
                    if (draft.Enabled is bool enabled)
                        KitService.SetEnabled(kit, enabled);
                }
                if (xgk)
                    KitService.Reload(true);
            });
            _drafts.Clear();
            _editors.Clear();
            _status = "Applied";
        }

        private List<KitAssemblyEditor> EditorsFor(Kit kit)
        {
            bool pending = _drafts.TryGetValue(kit.Id, out Draft? draft) && draft.Assembly;
            if (_editors.TryGetValue(kit.Id, out var cached) && (pending || cached.Version == KitService.Version) && cached.Editors.Count == kit.Assemblies.Count)
                return cached.Editors;
            List<KitAssemblyEditor> editors = new();
            foreach (KitAssemblyInfo assembly in kit.Assemblies)
            {
                KitAssemblyEditor editor = new() { Root = kit.RootFull, FolderEditable = false };
                editor.Load(assembly.Assembly);
                editor.KitAssemblies = () => KitService.Kits.Where(k => (kit.User || !k.User) && !string.Equals(k.Id, kit.Id, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(k => k.Assemblies).Where(a => !a.Native).Select(a => a.Assembly.Name)
                    .Concat(editors.Where(e => !ReferenceEquals(e, editor)).Select(e => e.Value.Name));
                editor.IsEditorAssembly = name => editors.Any(e => e.Value.IsEditor && string.Equals(e.Value.Name, name, StringComparison.OrdinalIgnoreCase))
                    || KitService.Kits.SelectMany(k => k.Assemblies).Any(a => a.Assembly.IsEditor && string.Equals(a.Assembly.Name, name, StringComparison.OrdinalIgnoreCase));
                editors.Add(editor);
            }
            _editors[kit.Id] = (KitService.Version, editors);
            return editors;
        }

        // ------------------------------------------------------------
        // List
        // ------------------------------------------------------------

        private static bool InGroup(Kit kit, Group group) => kit.User ? group == Group.User
            : group != Group.User && (kit.Platform == KitPlatform.Both || kit.Platform == (group == Group.Editor ? KitPlatform.Editor : KitPlatform.Runtime));

        private static string TitleOf(Group group) => group switch { Group.User => "User Editor Kits", Group.Editor => "Editor Kits", _ => "Runtime Kits" };

        private bool Matches(Kit kit, string query)
        {
            if (query.Length > 0 && !kit.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                return false;
            return _filter switch
            {
                Filter.User => kit.User,
                Filter.Editor => InGroup(kit, Group.Editor) || kit.User,
                Filter.Runtime => InGroup(kit, Group.Runtime),
                Filter.Conflicts => KitService.ConflictRows(kit).Count > 0,
                Filter.Errors => kit.State == KitState.Error,
                _ => true,
            };
        }

        private void DrawList(Vector2 size)
        {
            Gui.Space(4.0f);
            using (Gui.Horizontal(4.0f))
            {
                Gui.Space(4.0f);
                Gui.SearchField("##kits_search", _search, size.x - 42.0f);
                using var plus = Gui.Canvas("##kits_plus", new Vector2(26.0f, 22.0f));
                if (ToggleButton.Draw(plus.Draw, "##kits_plus_btn", Rect.FromXYWH(0.0f, 0.0f, 26.0f, 22.0f), Icon.Plus, null, null, null, "Add a kit", _plusOpen, true, ToggleDot.None).Clicked())
                {
                    _plusOpen = true;
                    Gui.OpenPopup("##kits_plus_menu");
                }
                if (_hookMenu)
                {
                    _hookMenu = false;
                    _plusOpen = true;
                    Gui.OpenPopup("##kits_plus_menu");
                }
                DrawPlusMenu();
            }
            float FilterWidth(Filter filter) => Gui.MeasureText(filter.ToString()).x + 20.0f;
            int lines = 1;
            float used = 6.0f;
            foreach (Filter filter in Enum.GetValues<Filter>())
            {
                if (used > 6.0f && used + FilterWidth(filter) > size.x - 4.0f)
                {
                    lines++;
                    used = 6.0f;
                }
                used += FilterWidth(filter) + 3.0f;
            }
            float filterHeight = 6.0f + lines * 24.0f;
            using (var bar = Gui.Canvas("##kits_filter", new Vector2(size.x, filterHeight)))
            {
                float x = 6.0f;
                float top = 4.0f;
                foreach (Filter filter in Enum.GetValues<Filter>())
                {
                    string label = filter.ToString();
                    float w = FilterWidth(filter);
                    if (x > 6.0f && x + w > size.x - 4.0f)
                    {
                        x = 6.0f;
                        top += 24.0f;
                    }
                    if (ToggleButton.Draw(bar.Draw, "##kits_f" + label, Rect.FromXYWH(x, top, w, 22.0f), Icon.None, null, label, null, "Filter the list",
                        _filter == filter, true, ToggleDot.Radio).Clicked())
                        _filter = filter;
                    x += w + 3.0f;
                }
            }

            string query = _search.Text.Trim();
            List<(int Kind, Group Group, Kit? Kit, KitAssemblyInfo? Assembly, int Count)> rows = new();
            foreach (Group group in Enum.GetValues<Group>())
            {
                List<Kit> kits = KitService.Kits.Where(k => InGroup(k, group) && Matches(k, query)).ToList();
                rows.Add((0, group, null, null, kits.Count));
                if (_folded.Contains(group))
                    continue;
                foreach (Kit kit in kits)
                {
                    rows.Add((1, group, kit, null, 0));
                    foreach (KitAssemblyInfo assembly in kit.Assemblies.Where(a => kit.User || a.Assembly.IsEditor == (group == Group.Editor)))
                        rows.Add((2, group, kit, assembly, 0));
                }
                if (kits.Count == 0)
                    rows.Add((3, group, null, null, 0));
            }
            using var scroll = Gui.ScrollArea("##kits_list", new Vector2(size.x, MathF.Max(size.y - 26.0f - filterHeight - 16.0f, 40.0f)));
            float height = rows.Sum(r => r.Kind switch { 0 => GroupHeight, 2 => SubRowHeight, _ => RowHeight });
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##kits_rows", new Vector2(width, height));
            Painter draw = canvas.Draw;
            float y = 0.0f;
            int stripe = 0;
            foreach ((int kind, Group group, Kit? kit, KitAssemblyInfo? assembly, int count) in rows)
            {
                if (kind == 0)
                {
                    Rect header = Rect.FromXYWH(0.0f, y, width, GroupHeight);
                    Result hit = Gui.HitArea("##kits_group" + group, header);
                    draw.RectFilled(header, hit.Hovered() ? Style.Color(StyleColor.PanelHeaderHover) : Style.Color(StyleColor.PanelHeaderBg));
                    KitGui.Chevron(draw, new Vector2(12.0f, y + GroupHeight * 0.5f), !_folded.Contains(group), Style.Color(StyleColor.TextDim));
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(24.0f, KitGui.TextY(y, GroupHeight)), Style.Color(StyleColor.Text), TitleOf(group));
                    string number = count.ToString();
                    draw.Text(new Vector2(width - 10.0f - Gui.MeasureText(number).x, KitGui.TextY(y, GroupHeight)), Style.Color(StyleColor.TextDim), number);
                    if (hit.Hovered() && group == Group.User)
                        Gui.Tooltip("Yours, in every project you open. They aren't shared and never go into a game");
                    if (hit.Clicked() && !_folded.Remove(group))
                        _folded.Add(group);
                    y += GroupHeight;
                    stripe = 0;
                    continue;
                }
                if (kind == 3)
                {
                    draw.Text(new Vector2(12.0f, KitGui.TextY(y, RowHeight)), Style.Color(StyleColor.TextDim),
                        query.Length > 0 || _filter != Filter.All ? "No matching kits" : group == Group.User ? "None yet. Use + and choose Me, All Projects" : "None");
                    y += RowHeight;
                    continue;
                }
                float rowHeight = kind == 2 ? SubRowHeight : RowHeight;
                Rect rect = Rect.FromXYWH(0.0f, y, width, rowHeight);
                bool selected = string.Equals(kit!.Id, _selected, StringComparison.OrdinalIgnoreCase);
                Result rowHit = Gui.HitArea($"##kit_row_{group}_{kit.Id}_{assembly?.Assembly.Name}", rect);
                if (rowHit.Clicked())
                    Select(kit.Id, selected ? _tab : "all");
                if (selected && kind == 1)
                {
                    draw.RectFilled(rect, Style.Color(StyleColor.Selection));
                    draw.RectFilled(Rect.FromXYWH(0.0f, y, 3.0f, rowHeight), Style.Color(StyleColor.Accent));
                }
                else if (rowHit.Hovered())
                    draw.RectFilled(rect, Style.Color(StyleColor.ButtonHover));
                else if (stripe % 2 == 1)
                    draw.RectFilled(rect, new Color32(255, 255, 255, 7));
                stripe++;
                float cy = y + rowHeight * 0.5f;
                if (kind == 2)
                {
                    draw.Icon(Icon.Object, new Vector2(40.0f, cy), 12.0f, Style.Color(StyleColor.TextDim));
                    string dll = assembly!.Assembly.Name + ".dll";
                    string dllVersion = VersionOf(assembly);
                    float dllVersionWidth = Gui.MeasureText(dllVersion).x;
                    draw.Text(new Vector2(width - 8.0f - dllVersionWidth, KitGui.TextY(y, rowHeight)), Style.Color(StyleColor.TextDim), dllVersion);
                    string shown;
                    using (Gui.Font(FontStyle.Mono))
                    {
                        shown = KitGui.FitStart(dll, width - 50.0f - dllVersionWidth - 16.0f);
                        draw.Text(new Vector2(50.0f, KitGui.TextY(y, rowHeight)), Style.Color(StyleColor.TextDim), shown);
                    }
                    if (rowHit.Hovered())
                        Gui.Tooltip($"{dll} {dllVersion} · {(assembly.Assembly.IsEditor ? "Editor" : "Runtime")}");
                    y += rowHeight;
                    continue;
                }
                KitGui.Dot(draw, new Vector2(11.0f, cy), KitGui.StateColor(kit.State));
                KitGui.KitIcon(draw, kit, new Vector2(25.0f, cy), 13.0f);
                bool conflicts = KitService.ConflictRows(kit).Count > 0;
                string? off = kit.Enabled ? null : kit.User ? "Off here" : "Off";
                float offWidth = off is null ? 0.0f : Gui.MeasureText(off).x + 8.0f;
                if (off is not null)
                    draw.Text(new Vector2(width - offWidth - (conflicts ? 18.0f : 0.0f), KitGui.TextY(y, rowHeight)), Style.Color(selected ? StyleColor.TextSelected : StyleColor.TextDim), off);
                float nameRoom = width - 36.0f - 8.0f - (conflicts ? 18.0f : 0.0f) - offWidth;
                Color32 nameColor = kit.IsGit ? new Color32(150, 150, 150, 140) : Style.Color(selected ? StyleColor.TextSelected : StyleColor.Text);
                draw.Text(new Vector2(36.0f, KitGui.TextY(y, rowHeight)), nameColor, KitGui.Fit(kit.Name, nameRoom));
                if (conflicts)
                    draw.Icon(Icon.Warning, new Vector2(width - 16.0f, cy), 12.0f, KitGui.WarnColor);
                if (rowHit.Hovered())
                    Gui.Tooltip($"{kit.Name} · {kit.TypeLabel} kit · {kit.StateText}");
                y += rowHeight;
            }
        }

        private static string VersionOf(KitAssemblyInfo assembly)
        {
            string version = assembly.Dll?.Manifest?.Version ?? assembly.Assembly.Version;
            return version.Length > 0 ? version : "—";
        }

        private void DrawPlusMenu()
        {
            using var popup = Gui.Popup("##kits_plus_menu", new Vector2(0.0f, 24.0f), new Vector2(200.0f, 0.0f), 4.0f);
            if (!popup.IsOpen)
            {
                _plusOpen = false;
                return;
            }
            using var canvas = Gui.Canvas("##kits_plus_items", new Vector2(192.0f, 4 * 24.0f));
            Painter draw = canvas.Draw;
            if (ToggleButton.Draw(draw, "##kits_from_dll", Rect.FromXYWH(0.0f, 0.0f, 192.0f, 22.0f), Icon.Code, KitGui.DllColor, "From DLL...", null,
                "Add a managed or native DLL kit", false, true, ToggleDot.None).Clicked())
            {
                Gui.ClosePopup();
                BrowseDll();
            }
            if (ToggleButton.Draw(draw, "##kits_from_folder", Rect.FromXYWH(0.0f, 24.0f, 192.0f, 22.0f), Icon.FolderOpen, KitGui.FolderColor, "From Folder...", null,
                "Add a folder with .xgk files as a kit, linked in place", false, true, ToggleDot.None).Clicked())
            {
                Gui.ClosePopup();
                BrowseFolder();
            }
            if (ToggleButton.Draw(draw, "##kits_new_folder", Rect.FromXYWH(0.0f, 48.0f, 192.0f, 22.0f), Icon.Folder, KitGui.FolderColor, "Create Kit Folder...", null,
                "Create a kit folder with its .xgk assemblies", false, true, ToggleDot.None).Clicked())
            {
                Gui.ClosePopup();
                _create.Open();
            }
            ToggleButton.Draw(draw, "##kits_from_git", Rect.FromXYWH(0.0f, 72.0f, 192.0f, 22.0f), Icon.Branch, KitGui.GitColor, "From Git URL...", "Later",
                "Git kits are a future feature", false, false, ToggleDot.None);
        }

        // ------------------------------------------------------------
        // Details
        // ------------------------------------------------------------

        private void DrawDetails(float height)
        {
            Kit? kit = _selected is null ? null : KitService.Find(_selected);
            if (kit is null && KitService.Kits.Count > 0)
            {
                kit = KitService.Kits[0];
                _selected = kit.Id;
            }
            if (kit is null)
            {
                Gui.Space(16.0f);
                using (Gui.Horizontal(0.0f))
                {
                    Gui.Space(16.0f);
                    using (Gui.Vertical())
                    {
                        Gui.Label("No kits yet. Use + to add a DLL, add a kit folder or create one.");
                        if (KitService.RegistryError is string error)
                            KitGui.Message("##kits_registry", error, KitGui.ErrorText, Icon.Error);
                    }
                }
                return;
            }
            DrawHeader(kit);
            List<Section> sections = Sections(kit);
            List<string> ids = new() { "all" };
            _tabs.Clear();
            _tabs.Add(SideTab.All("All"));
            for (int i = 0; i < sections.Count; i++)
            {
                _tabs.Add(new SideTab(sections[i].Tooltip, sections[i].Icon) { Dot = sections[i].Dot, DividerBefore = i == 0 });
                ids.Add(sections[i].Id);
            }
            int selected = Math.Max(ids.IndexOf(_tab), 0);
            float tabsHeight = MathF.Max(height - HeaderHeight - 8.0f, 60.0f);
            using (Gui.Horizontal(0.0f))
            {
                SideTabs.Draw("##kit_tabs", tabsHeight, TabEdge.Left, _tabs, ref selected);
                _tab = ids[selected];
                using var scroll = Gui.ScrollArea("##kit_details", new Vector2(0.0f, tabsHeight));
                using (Gui.Horizontal(0.0f))
                {
                    Gui.Space(8.0f);
                    using (Gui.Vertical())
                    {
                        Gui.Space(6.0f);
                        foreach (Section section in sections)
                            if (_tab == "all" || _tab == section.Id)
                                using (Gui.Id(section.Id))
                                    section.Draw();
                        Gui.Space(8.0f);
                    }
                    Gui.Space(8.0f);
                }
            }
        }

        private void DrawHeader(Kit kit)
        {
            float width = Gui.AvailableSize.x;
            using var canvas = Gui.Canvas("##kit_header", new Vector2(width, HeaderHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight), Style.Color(StyleColor.PanelHeaderBg));
            KitGui.KitIcon(draw, kit, new Vector2(20.0f, HeaderHeight * 0.5f - 1.0f), 20.0f);
            float right = width - 8.0f;
            if (ToggleButton.Draw(draw, "##kit_remove", Rect.FromXYWH(right - 26.0f, 13.0f, 26.0f, 22.0f), Icon.Trash, null, null, null, "Remove this kit", false, true, ToggleDot.None).Clicked())
                ConfirmRemove(kit);
            right -= 30.0f;
            if (!kit.IsGit)
            {
                bool active = EnabledOf(kit);
                float activeWidth = kit.User ? 110.0f : 78.0f;
                if (ToggleButton.Draw(draw, "##kit_active", Rect.FromXYWH(right - activeWidth, 13.0f, activeWidth, 22.0f), Icon.None, null, kit.User ? "Active Here" : "Active", null,
                    kit.User ? $"Load this kit in {ProjectService.Current?.Name}. Other projects keep their own setting" : "Load this kit", active, true, ToggleDot.Check).Clicked())
                    DraftOf(kit).Enabled = !active == kit.Enabled ? null : !active;
                right -= activeWidth + 4.0f;
            }
            float room = right - 44.0f;
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(40.0f, 7.0f), Style.Color(StyleColor.Text), KitGui.Fit(kit.Name, room));
            string line = $"{(kit.User ? "User" : "Project")} · {kit.TypeLabel} kit · {KitGui.PlatformText(PlatformOf(kit))} · ";
            draw.Text(new Vector2(40.0f, 26.0f), Style.Color(StyleColor.TextDim), line);
            float x = 40.0f + Gui.MeasureText(line).x;
            KitGui.Dot(draw, new Vector2(x + 4.0f, 26.0f + MathF.Round(Gui.MeasureText("A").y * 0.5f)), KitGui.StateColor(kit.State));
            draw.Text(new Vector2(x + 12.0f, 26.0f), Style.Color(StyleColor.TextDim), KitGui.Fit(kit.StateText, MathF.Max(room - (x + 12.0f - 40.0f), 30.0f)));
        }

        private void ConfirmRemove(Kit kit)
        {
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Kit",
                Message = kit.User ? $"Remove {kit.Name} from every project?" : $"Remove {kit.Name} from the project?",
                Detail = kit.User ? "To turn it off only here, use Active Here instead.\n" + (kit.IsFolder ? "Its folder stays on disk." : kit.Entry.InPlace == true ? "The DLL stays on disk." : "Your copy of the DLL is deleted.")
                    : kit.IsFolder ? $"The folder {kit.RootFull} stays on disk." : $"Library/Kits/{kit.Id} and its extracted assets are deleted.",
                YesLabel = "Remove",
                NoLabel = "Cancel",
                Confirm = () =>
                {
                    _drafts.Remove(kit.Id);
                    KitService.Remove(kit);
                },
            });
        }

        private List<Section> Sections(Kit kit)
        {
            List<Section> sections = new();
            if (kit.User)
                sections.Add(new Section("user", Icon.Account, "User Kit", null, DrawUser));
            if (kit.IsGit)
                sections.Add(new Section("git", Icon.Branch, "Git Source", null, () => DrawGit(kit)));
            if (kit.IsDll)
            {
                sections.Add(new Section("bin", Icon.Code, "Binary", RuntimeReferencesEditor(kit) ? KitGui.WarnColor : null, () => DrawBinary(kit)));
                if (kit.Entry.ScriptModule is not null || kit.Assemblies.Any(a => !a.Native))
                    sections.Add(new Section("mod", Icon.Stack, "Script Module", null, () => DrawModule(kit)));
            }
            if (kit.IsFolder)
            {
                sections.Add(new Section("asm", Icon.Object, "Assemblies", KitService.BuildErrorsOf(kit).Count > 0 ? KitGui.ErrorColor : null, () => DrawAssemblies(kit)));
                sections.Add(new Section("xgk", Icon.Puzzle, "Assembly Settings (.xgk)", _drafts.TryGetValue(kit.Id, out Draft? d) && d.Assembly ? KitGui.WarnColor : null, () => DrawAssemblySettings(kit)));
                if (!kit.User)
                    sections.Add(new Section("data", Icon.Image, "Kit Assets", AssetFiles(kit).Any(f => BuildStateOf(kit, f).Failed) ? KitGui.ErrorColor : null, () => DrawFolderAssets(kit)));
                sections.Add(new Section("res", Icon.Data, "Embedded Resources", null, () => DrawResources(kit)));
            }
            if (kit.IsDll && !kit.User)
                sections.Add(new Section("data", Icon.Image, "Kit Assets", NeedsAttention(kit) > 0 ? KitGui.WarnColor : null, () => DrawAssets(kit)));
            if (KitService.ConflictRows(kit).Count > 0)
                sections.Add(new Section("conf", Icon.Warning, "Conflicts with Assets", KitGui.WarnColor, () => DrawConflicts(kit)));
            return sections;
        }

        private static void DrawUser()
        {
            using var card = Gui.Card("##kit_user", "User Kit", Icon.Account, null, Style.Color(StyleColor.AccentHover));
            if (!card.IsOpen)
                return;
            Gui.PropertyLabel("Added For", "Me, all projects");
            Gui.PropertyLabel("In a Game Build", "Never included");
            Gui.PropertyLabel("Project Use", "Scripts and assets can't depend on it");
        }

        private static void DrawGit(Kit kit)
        {
            using var card = Gui.Card("##kit_git", "Git Source", Icon.Branch, null, KitGui.GitColor);
            if (!card.IsOpen)
                return;
            if (kit.Entry.Source.Length > 0)
                Gui.PropertyLabel("URL", kit.Entry.Source);
            using var canvas = Gui.Canvas("##git_note", new Vector2(0.0f, 36.0f));
            canvas.Draw.Text(new Vector2(0.0f, 0.0f), Style.Color(StyleColor.TextDim), "Git kits are a future feature. A repo-backed kit would show its URL,");
            canvas.Draw.Text(new Vector2(0.0f, 17.0f), Style.Color(StyleColor.TextDim), "branch or tag, and a Pull button here.");
        }

        private bool RuntimeReferencesEditor(Kit kit) =>
            PlatformOf(kit) == KitPlatform.Runtime && kit.Assemblies.Any(a => a.Dll is { Managed: true } dll && KitDetect.PlatformFromReferences(dll.References) == KitPlatform.Editor);

        private void DrawBinary(Kit kit)
        {
            Gui.CardAction(Icon.FolderOpen, kit.User ? "Show the DLL in its folder" : "Reveal in Library: show the copy in the Library folder");
            using var card = Gui.Card("##kit_bin", "Binary", Icon.Code, null, KitGui.DllColor);
            if (Gui.TakeCardAction())
                FileManager.OpenFolder(kit.StoreFull);
            if (!card.IsOpen)
                return;
            Gui.PropertyLabel("Source", kit.Entry.Source.Replace(KitSource.EditorFolder, "<editor folder>"));
            if (kit.User)
                Gui.PropertyLabel("Load From", kit.Entry.InPlace == true ? "Use in Place" : "Copy");
            float labelWidth = KitGui.LabelWidth(Gui.AvailableSize.x);
            foreach (KitAssemblyInfo assembly in kit.Assemblies)
            {
                using (Gui.Id(assembly.Assembly.Name))
                {
                    if (kit.Assemblies.Count > 1)
                        Gui.PropertyLabel("File", Path.GetFileName(assembly.Output));
                    using (Gui.Horizontal(0.0f))
                    {
                        KitGui.LabelCell("##l_kind", "Kind", labelWidth);
                        using var canvas = Gui.Canvas("##kind", new Vector2(0.0f, KitGui.Row));
                        string kind = assembly.Native ? "Native" : "Managed";
                        canvas.Draw.Text(new Vector2(0.0f, KitGui.TextY(0.0f, KitGui.Row)), Style.Color(StyleColor.Text), kind);
                        KitGui.Chip(canvas.Draw, assembly.Native ? "Copied only" : "Loaded dynamically", Gui.MeasureText(kind).x + 8.0f, 11.0f);
                    }
                    if (assembly.Dll is { Managed: true } dll)
                        Gui.PropertyLabel("References", string.Join(", ", dll.References.Where(r => !r.StartsWith("System", StringComparison.Ordinal) && r is not "netstandard" and not "mscorlib")));
                }
            }
            int platform = PlatformOf(kit) == KitPlatform.Editor ? 0 : 1;
            if (kit.User)
                Gui.PropertyLabel("Platform", "Editor");
            else if (Gui.Combo("Platform", ref platform, _platforms))
            {
                KitPlatform chosen = platform == 0 ? KitPlatform.Editor : KitPlatform.Runtime;
                DraftOf(kit).Platform = chosen == kit.Platform ? null : chosen;
            }
            Gui.Tooltip("Editor kits load only in the editor; runtime kits also ship with the game");
            KitDllInfo? info = kit.Assemblies.Select(a => a.Dll).FirstOrDefault(d => d is not null);
            bool asDetected = info is not null && info.PlatformSource != "ask" && PlatformOf(kit) == info.Platform;
            Gui.PropertyLabel("Detected", asDetected ? KitImportDialog.HowDetected(info!.PlatformSource) : KitImportDialog.HowDetected("ask"));
            if (RuntimeReferencesEditor(kit))
                KitGui.Message("##bin_mismatch", "It references the editor API, so it can't run in a player", KitGui.WarnColor);
            foreach (string warning in kit.Warnings)
                KitGui.Message("##bin_warn" + warning.GetHashCode(), warning, KitGui.WarnColor);
            if (kit.Error is string error)
                KitGui.Message("##bin_error", error, KitGui.ErrorText, Icon.Error);
        }

        private void DrawModule(Kit kit)
        {
            using var card = Gui.Card("##kit_mod", "Script Module", Icon.Stack, null, Style.Color(StyleColor.Icon));
            if (!card.IsOpen)
                return;
            KitScriptModule? module = kit.Entry.ScriptModule;
            Draft? draft = _drafts.GetValueOrDefault(kit.Id);
            bool attach = draft?.Attach ?? module?.Attach ?? false;
            using (var canvas = Gui.Canvas("##mod_toggle", new Vector2(0.0f, 26.0f)))
            {
                if (ToggleButton.Draw(canvas.Draw, "##mod_attach", Rect.FromXYWH(0.0f, 0.0f, 196.0f, 22.0f), Icon.None, null, "Attach as Script Module", null,
                    module is null ? "This DLL has no script module type" : "Attach to the module tree when the kit activates", attach, module is not null, ToggleDot.Check).Clicked()
                    && module is not null)
                    DraftOf(kit).Attach = !attach == module.Attach ? null : !attach;
            }
            if (module is null || !attach)
                return;
            Gui.PropertyLabel("Module Id", module.Id);
            string parent = draft?.Parent ?? module.Parent;
            int index = Math.Max(Array.IndexOf(_parents, parent), 0);
            if (Gui.Combo("Parent Node", ref index, _parents))
                DraftOf(kit).Parent = _parents[index] == module.Parent ? null : _parents[index];
            Gui.PropertyLabel("State", KitService.IsModuleRunning(kit) ? "Running" : "Not running");
        }

        private static void DrawAssemblies(Kit kit)
        {
            Gui.CardAction(Icon.Rotate, "Rebuild Kit: compile every .xgk in this kit");
            using (var card = Gui.Card("##kit_asm", "Assemblies", Icon.Object, null, Style.Color(StyleColor.Icon)))
            {
                if (Gui.TakeCardAction() && ProjectService.Current is { } project)
                {
                    ProjectFiles.Generate(project);
                    _ = ProjectService.BuildScripts();
                }
                if (card.IsOpen)
                {
                    Gui.PropertyLabel("Folder", kit.RootFull);
                    using var canvas = Gui.Canvas("##asm_table", new Vector2(0.0f, 22.0f * (kit.Assemblies.Count + 1)));
                    Painter draw = canvas.Draw;
                    float width = canvas.Bounds.Width;
                    float versionX = MathF.Round(width * 0.46f);
                    float platformX = MathF.Round(width * 0.6f);
                    float buildX = MathF.Round(width * 0.78f);
                    draw.Text(new Vector2(4.0f, KitGui.TextY(0.0f, 22.0f)), Style.Color(StyleColor.TextDim), "Output DLL");
                    draw.Text(new Vector2(versionX, KitGui.TextY(0.0f, 22.0f)), Style.Color(StyleColor.TextDim), "Version");
                    draw.Text(new Vector2(platformX, KitGui.TextY(0.0f, 22.0f)), Style.Color(StyleColor.TextDim), "Platform");
                    draw.Text(new Vector2(buildX, KitGui.TextY(0.0f, 22.0f)), Style.Color(StyleColor.TextDim), "Build");
                    draw.Line(new Vector2(0.0f, 21.5f), new Vector2(width, 21.5f), Style.Color(StyleColor.Border));
                    for (int i = 0; i < kit.Assemblies.Count; i++)
                    {
                        KitAssemblyInfo assembly = kit.Assemblies[i];
                        float y = 22.0f * (i + 1);
                        if (i % 2 == 1)
                            draw.RectFilled(Rect.FromXYWH(0.0f, y, width, 22.0f), new Color32(255, 255, 255, 6));
                        using (Gui.Font(FontStyle.Mono))
                            draw.Text(new Vector2(4.0f, KitGui.TextY(y, 22.0f)), Style.Color(StyleColor.Text), KitGui.FitStart(assembly.Assembly.Name + ".dll", versionX - 10.0f));
                        draw.Text(new Vector2(versionX, KitGui.TextY(y, 22.0f)), Style.Color(StyleColor.TextDim), VersionOf(assembly));
                        KitGui.Chip(draw, assembly.Assembly.IsEditor ? "Editor" : "Runtime", platformX, y + 11.0f);
                        (bool ok, string text) = KitService.BuildStatusOf(assembly);
                        Color32 color = ok ? KitGui.OkColor : text == "Failed" ? KitGui.ErrorText : Style.Color(StyleColor.TextDim);
                        if (ok)
                            KitGui.Check(draw, new Vector2(buildX + 5.0f, y + 11.0f), color);
                        else if (text == "Failed")
                            KitGui.Cross(draw, new Vector2(buildX + 5.0f, y + 11.0f), color);
                        draw.Text(new Vector2(buildX + 16.0f, KitGui.TextY(y, 22.0f)), color, text);
                    }
                }
            }
            IReadOnlyList<string> errors = KitService.BuildErrorsOf(kit);
            if (errors.Count == 0)
                return;
            using var log = Gui.Card("##kit_log", "Build Log", Icon.Error, null, KitGui.ErrorColor);
            if (!log.IsOpen)
                return;
            List<string> lines = errors.Select(e => e.StartsWith(kit.RootFull, StringComparison.OrdinalIgnoreCase) ? e[(kit.RootFull.Length + 1)..] : e).ToList();
            using var body = Gui.Canvas("##log_lines", new Vector2(0.0f, lines.Count * 18.0f + 8.0f));
            body.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, body.Bounds.Width, body.Bounds.Height), new Color32(26, 26, 26, 255), 2.0f);
            using (Gui.Font(FontStyle.Mono))
                for (int i = 0; i < lines.Count; i++)
                    body.Draw.Text(new Vector2(6.0f, 4.0f + i * 18.0f), KitGui.ErrorText, KitGui.Fit(lines[i], body.Bounds.Width - 12.0f));
            Gui.Tooltip(string.Join("\n", lines));
        }

        private void DrawAssemblySettings(Kit kit)
        {
            Gui.CardAction(Icon.File, "Open as Text: open the .xgk files in the script editor");
            using var card = Gui.Card("##kit_xgk", "Assembly Settings (.xgk)", Icon.Puzzle, null, Style.Color(StyleColor.Icon));
            if (Gui.TakeCardAction())
                foreach (KitAssemblyInfo assembly in kit.Assemblies)
                    ScriptEditor.Open(assembly.File);
            if (!card.IsOpen)
                return;
            List<KitAssemblyEditor> editors = EditorsFor(kit);
            for (int i = 0; i < editors.Count; i++)
            {
                KitAssemblyEditor editor = editors[i];
                using (var header = Gui.Canvas("##xgk_fo" + i, new Vector2(0.0f, 26.0f)))
                {
                    Painter draw = header.Draw;
                    float width = header.Bounds.Width;
                    Rect rect = Rect.FromXYWH(0.0f, 1.0f, width, 24.0f);
                    Result hit = Gui.HitArea("##xgk_fo_hit" + i, rect);
                    draw.RectFilled(rect, hit.Hovered() ? Style.Color(StyleColor.PanelHeaderHover) : Style.Color(StyleColor.PanelHeaderBg), 3.0f);
                    KitGui.Chevron(draw, new Vector2(10.0f, 13.0f), editor.Open, Style.Color(StyleColor.Text));
                    draw.Icon(Icon.Puzzle, new Vector2(26.0f, 13.0f), 12.0f, Style.Color(StyleColor.TextDim));
                    string name = Path.GetFileName(kit.Assemblies[i].File);
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(38.0f, KitGui.TextY(1.0f, 24.0f)), Style.Color(StyleColor.Text), KitGui.Fit(name, width - 120.0f));
                    KitGui.Chip(draw, editor.Value.IsEditor ? "Editor" : "Runtime", width - 6.0f, 13.0f, true);
                    if (hit.Clicked())
                        editor.Open = !editor.Open;
                }
                if (!editor.Open)
                    continue;
                using (Gui.Horizontal(0.0f))
                {
                    Gui.Space(4.0f);
                    using (Gui.Vertical())
                    {
                        Gui.Space(2.0f);
                        if (editor.OnGUI())
                            DraftOf(kit).Assembly = true;
                        Gui.Space(6.0f);
                    }
                    Gui.Space(4.0f);
                }
            }
            if (_drafts.TryGetValue(kit.Id, out Draft? draft) && draft.Assembly)
                foreach (string error in KitRules.ValidateAssemblies(editors.Select(e => e.Value).ToList()).Take(3))
                    KitGui.Message("##xgk_err" + error.GetHashCode(), error, KitGui.ErrorText, Icon.Error);
        }

        private static void DrawResources(Kit kit)
        {
            using var card = Gui.Card("##kit_res", "Embedded Resources", Icon.Data, null, Style.Color(StyleColor.IconData));
            if (!card.IsOpen)
                return;
            List<string> files = new();
            foreach (KitAssemblyInfo assembly in kit.Assemblies.Where(a => a.Assembly.EmbedAssets && Directory.Exists(a.IncludeFull)))
            {
                try
                {
                    files.AddRange(Directory.EnumerateFiles(assembly.IncludeFull, "*", SearchOption.AllDirectories)
                        .Where(f => !f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(KitAssembly.Extension, StringComparison.OrdinalIgnoreCase)
                            && !AssetMeta.IsMetaPath(f) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                        .Select(f => Path.GetRelativePath(kit.RootFull, f).Replace('\\', '/')));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
            files = files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count == 0)
            {
                using var empty = Gui.Canvas("##res_empty", new Vector2(0.0f, 20.0f));
                empty.Draw.Text(new Vector2(0.0f, 2.0f), Style.Color(StyleColor.TextDim), "Nothing is embedded");
                return;
            }
            using var canvas = Gui.Canvas("##res_rows", new Vector2(0.0f, files.Count * 20.0f));
            for (int i = 0; i < files.Count; i++)
            {
                if (i % 2 == 1)
                    canvas.Draw.RectFilled(Rect.FromXYWH(0.0f, i * 20.0f, canvas.Bounds.Width, 20.0f), new Color32(255, 255, 255, 6));
                using (Gui.Font(FontStyle.Mono))
                    canvas.Draw.Text(new Vector2(4.0f, KitGui.TextY(i * 20.0f, 20.0f)), Style.Color(StyleColor.Text), KitGui.Fit(files[i], canvas.Bounds.Width - 8.0f));
            }
        }

        // ------------------------------------------------------------
        // Extracted Assets (DLL kits): Read-only in Library or Copy to Assets, per file
        // ------------------------------------------------------------

        private static List<KitAssetEntry> AssetFiles(Kit kit) => KitService.FilesOf(kit)
            .Where(f => !f.Path.EndsWith(KitAssembly.Extension, StringComparison.OrdinalIgnoreCase)).ToList();

        private static string IndexPathOf(Kit kit, KitAssetEntry file) => kit.RelRoot + "/" + file.Path;

        private static void RevealInNavigator(string indexPath)
        {
            if (Subsystem.Get<Tools>()?.OpenPanel(typeof(NavigatorPanel)) is NavigatorPanel navigator)
            {
                navigator.Reveal(indexPath);
                navigator.Focus();
            }
        }

        // The last build of a kit asset, as the card shows it: "Built", "Failed" (with the error), "Building",
        // "Not built", or "—" for files no importer takes.
        private static (string Text, bool Failed, string? Error) BuildStateOf(Kit kit, KitAssetEntry file)
        {
            if (ProjectService.Assets is not AssetDatabase assets)
                return ("—", false, null);
            string path = IndexPathOf(kit, file);
            if (!assets.Pipeline.CanImport(path))
                return ("—", false, null);
            if (assets.IsBuilding(path))
                return ("Building", false, null);
            if (assets.LastBuildOf(path) is AssetBuildResult result)
                return result.Status == AssetBuildStatus.Failed ? ("Failed", true, result.Error) : ("Built", false, null);
            return assets.GuidOf(path) is string guid && assets.Pipeline.ManifestOf(guid) is not null ? ("Built", false, null) : ("Not built", false, null);
        }

        // Folder kits: every asset in the kit folder (not .cs, .xgk or metas) with its type and last build. A click
        // selects it (the Inspector shows its import settings); a double-click shows it in the Navigator.
        private void DrawFolderAssets(Kit kit)
        {
            List<KitAssetEntry> files = AssetFiles(kit);
            using var card = Gui.Card("##kit_folder_assets", "Kit Assets", Icon.Image, null, Style.Color(StyleColor.IconMaterial));
            if (!card.IsOpen)
                return;
            List<(string Text, bool Failed, string? Error)> states = files.Select(f => BuildStateOf(kit, f)).ToList();
            using (var bulk = Gui.Canvas("##folder_assets_bulk", new Vector2(0.0f, 26.0f)))
            {
                Painter draw = bulk.Draw;
                float width = bulk.Bounds.Width;
                int built = states.Count(s => s.Text == "Built");
                int failed = states.Count(s => s.Failed);
                string summary = files.Count == 0 ? "No assets in this kit" : $"{files.Count} asset(s) · {built} built{(failed > 0 ? $" · {failed} failed" : string.Empty)}";
                draw.Text(new Vector2(0.0f, KitGui.TextY(0.0f, 22.0f)), failed > 0 ? KitGui.ErrorText : Style.Color(StyleColor.TextDim), summary);
                if (ToggleButton.Draw(draw, "##folder_assets_nav", Rect.FromXYWH(width - 130.0f, 0.0f, 130.0f, 22.0f), Icon.None, null, "Show in Navigator", null,
                    "Open the kit's folder in the Navigator", false, true, ToggleDot.None).Clicked())
                    RevealInNavigator(kit.RelRoot);
            }
            if (files.Count == 0)
                return;
            using var canvas = Gui.Canvas("##folder_assets_table", new Vector2(0.0f, 24.0f * (files.Count + 1)));
            Painter table = canvas.Draw;
            float w = canvas.Bounds.Width;
            float typeX = MathF.Round(w * 0.56f);
            float buildX = MathF.Round(w * 0.76f);
            table.Text(new Vector2(4.0f, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Asset");
            table.Text(new Vector2(typeX, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Type");
            table.Text(new Vector2(buildX, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Build");
            table.Line(new Vector2(0.0f, 23.5f), new Vector2(w, 23.5f), Style.Color(StyleColor.Border));
            for (int i = 0; i < files.Count; i++)
            {
                KitAssetEntry file = files[i];
                (string text, bool failed, string? error) = states[i];
                float y = 24.0f * (i + 1);
                Rect row = Rect.FromXYWH(0.0f, y, w, 24.0f);
                string indexPath = IndexPathOf(kit, file);
                Result hit = Gui.HitArea("##folder_asset" + i, row);
                if (hit.Clicked())
                {
                    _assetSelected = file.Path;
                    Selection.Set(new AssetRef(indexPath));
                }
                if ((hit & Result.DoubleClicked) != 0)
                    RevealInNavigator(indexPath);
                if (string.Equals(_assetSelected, file.Path, StringComparison.OrdinalIgnoreCase))
                    table.RectFilled(row, Style.Color(StyleColor.Selection));
                else if (i % 2 == 1)
                    table.RectFilled(row, new Color32(255, 255, 255, 6));
                AssetKind kind = AssetIndex.KindOf(Path.GetExtension(file.Path).TrimStart('.'));
                table.Icon(AssetIndex.IconOf(kind), new Vector2(12.0f, y + 12.0f), 14.0f, AssetIndex.IconColorOf(kind));
                float nameRight = typeX - 8.0f;
                if (AssetScope.IsEditorOnly(file.Path))
                {
                    nameRight -= 18.0f;
                    KitGui.Chip(table, "E", typeX - 6.0f, y + 12.0f, true, KitGui.EditorColor);
                }
                using (Gui.Font(FontStyle.Mono))
                    table.Text(new Vector2(24.0f, KitGui.TextY(y, 24.0f)), Style.Color(StyleColor.Text), KitGui.FitStart(file.Path, nameRight - 24.0f));
                table.Text(new Vector2(typeX, KitGui.TextY(y, 24.0f)), Style.Color(StyleColor.Text), KitGui.Fit(AssetIndex.LabelOf(kind), buildX - typeX - 6.0f));
                Color32 color = failed ? KitGui.ErrorText : text == "Built" ? KitGui.OkColor : Style.Color(StyleColor.TextDim);
                table.Text(new Vector2(buildX, KitGui.TextY(y, 24.0f)), color, KitGui.Fit(failed ? "Failed" : text, w - buildX - 4.0f));
                if (hit.Hovered())
                    Gui.Tooltip(error is null ? indexPath : $"{indexPath}\n{error}");
            }
        }

        private static int NeedsAttention(Kit kit) =>
            kit.Entry.Copies.Keys.Count(p => KitService.CopyStatus(kit, p) is KitCopyStatus.KitChanged or KitCopyStatus.BothChanged);

        private void DrawAssets(Kit kit)
        {
            List<KitAssetEntry> files = AssetFiles(kit);
            using (var card = Gui.Card("##kit_assets", "Kit Assets", Icon.Image, null, Style.Color(StyleColor.IconMaterial)))
            {
                if (!card.IsOpen)
                    return;
                int copied = files.Count(f => kit.Entry.Copies.ContainsKey(f.Path));
                int attention = NeedsAttention(kit);
                using (var bulk = Gui.Canvas("##assets_bulk", new Vector2(0.0f, 26.0f)))
                {
                    Painter draw = bulk.Draw;
                    float width = bulk.Bounds.Width;
                    draw.Text(new Vector2(0.0f, KitGui.TextY(0.0f, 22.0f)), Style.Color(StyleColor.TextDim),
                        $"{copied} of {files.Count} copied{(attention > 0 ? $" · {attention} need attention" : string.Empty)}");
                    if (ToggleButton.Draw(draw, "##assets_copyall", Rect.FromXYWH(width - 80.0f, 0.0f, 80.0f, 22.0f), Icon.None, null, "Copy All", null, "Copy every asset to Assets", false, true, ToggleDot.None).Clicked())
                        KitService.CopyAll(kit);
                    if (ToggleButton.Draw(draw, "##assets_allro", Rect.FromXYWH(width - 184.0f, 0.0f, 100.0f, 22.0f), Icon.None, null, "All Read-only", null, "Keep every asset read-only", false, true, ToggleDot.None).Clicked())
                    {
                        int kept = KitService.AllReadOnly(kit);
                        _status = kept > 0 ? $"{kept} edited copies were kept. Switch them one at a time to choose what happens to your changes." : null;
                    }
                }
                if (files.Count == 0)
                {
                    using var empty = Gui.Canvas("##assets_empty", new Vector2(0.0f, 20.0f));
                    empty.Draw.Text(new Vector2(0.0f, 2.0f), Style.Color(StyleColor.TextDim), "This kit has no assets");
                    return;
                }
                using var canvas = Gui.Canvas("##assets_table", new Vector2(0.0f, 24.0f * (files.Count + 1)));
                Painter table = canvas.Draw;
                float w = canvas.Bounds.Width;
                float typeX = MathF.Round(w * 0.28f);
                float modeX = MathF.Round(w * 0.40f);
                float statusX = MathF.Round(w * 0.64f);
                table.Text(new Vector2(4.0f, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Asset");
                table.Text(new Vector2(typeX, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Type");
                table.Text(new Vector2(modeX, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Mode");
                table.Text(new Vector2(statusX, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Status");
                table.Line(new Vector2(0.0f, 23.5f), new Vector2(w, 23.5f), Style.Color(StyleColor.Border));
                for (int i = 0; i < files.Count; i++)
                {
                    KitAssetEntry file = files[i];
                    float y = 24.0f * (i + 1);
                    Rect row = Rect.FromXYWH(0.0f, y, w, 24.0f);
                    bool selected = string.Equals(_assetSelected, file.Path, StringComparison.OrdinalIgnoreCase);
                    Result rowHit = Gui.HitArea("##asset_row" + i, row);
                    if (rowHit.Clicked())
                    {
                        _assetSelected = file.Path;
                        Selection.Set(new AssetRef(IndexPathOf(kit, file)));
                    }
                    if ((rowHit & Result.DoubleClicked) != 0)
                        RevealInNavigator(IndexPathOf(kit, file));
                    if (selected)
                        table.RectFilled(row, Style.Color(StyleColor.Selection));
                    else if (i % 2 == 1)
                        table.RectFilled(row, new Color32(255, 255, 255, 6));
                    AssetKind kind = AssetIndex.KindOf(Path.GetExtension(file.Path).TrimStart('.'));
                    table.Icon(AssetIndex.IconOf(kind), new Vector2(12.0f, y + 12.0f), 14.0f, AssetIndex.IconColorOf(kind));
                    using (Gui.Font(FontStyle.Mono))
                        table.Text(new Vector2(24.0f, KitGui.TextY(y, 24.0f)), Style.Color(StyleColor.Text), KitGui.Fit(Path.GetFileName(file.Path), typeX - 30.0f));
                    table.Text(new Vector2(typeX, KitGui.TextY(y, 24.0f)), Style.Color(StyleColor.Text), KitGui.Fit(AssetIndex.LabelOf(kind), modeX - typeX - 6.0f));
                    KitCopyStatus? status = KitService.CopyStatus(kit, file.Path);
                    float segment = MathF.Min(statusX - modeX - 8.0f, 140.0f);
                    float half = MathF.Floor(segment * 0.5f);
                    table.RectFilled(Rect.FromXYWH(modeX - 1.0f, y + 2.0f, segment + 2.0f, 20.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
                    if (ToggleButton.Draw(table, "##mode_ro" + i, Rect.FromXYWH(modeX, y + 3.0f, half, 18.0f), Icon.None, null, "Read-only", null,
                        "Use the kit's file from Library (read-only)", status is null, true, ToggleDot.None).Clicked() && status is KitCopyStatus current)
                        SwitchToReadOnly(kit, file.Path, current);
                    if (ToggleButton.Draw(table, "##mode_copy" + i, Rect.FromXYWH(modeX + half, y + 3.0f, segment - half, 18.0f), Icon.None, null, "Copy", null,
                        "Copy the file to Assets so you can edit it", status is not null, true, ToggleDot.None).Clicked() && status is null)
                    {
                        _assetSelected = file.Path;
                        _status = KitService.Copy(kit, file.Path);
                    }
                    (Icon icon, Color32 color, string text) = status switch
                    {
                        null => (Icon.Lock, Style.Color(StyleColor.TextDim), "Read-only in Library"),
                        KitCopyStatus.BothChanged => (Icon.Warning, KitGui.WarnColor, KitCopies.Label(KitCopyStatus.BothChanged)),
                        KitCopyStatus.KitChanged => (Icon.Rotate, KitGui.RuntimeColor, KitCopies.Label(KitCopyStatus.KitChanged)),
                        _ => (Icon.File, KitGui.OkColor, KitCopies.Label(status.Value)),
                    };
                    string? action = status switch { KitCopyStatus.BothChanged => "Compare", KitCopyStatus.KitChanged => "Update Copy", _ => null };
                    float actionWidth = action is null ? 0.0f : Gui.MeasureText(action).x + 16.0f;
                    table.Icon(icon, new Vector2(statusX + 6.0f, y + 12.0f), 12.0f, color);
                    table.Text(new Vector2(statusX + 16.0f, KitGui.TextY(y, 24.0f)), color, KitGui.Fit(text, w - statusX - 22.0f - actionWidth));
                    if (action is not null && ToggleButton.Draw(table, "##asset_act" + i, Rect.FromXYWH(w - actionWidth - 2.0f, y + 3.0f, actionWidth, 18.0f), Icon.None, null, action, null,
                        action == "Compare" ? "Compare your copy with the kit's new version" : "Replace the copy with the kit's new version", false, true, ToggleDot.None).Clicked())
                    {
                        _assetSelected = file.Path;
                        if (action == "Compare")
                        {
                            _comparePath = file.Path;
                            _openCompare = true;
                        }
                        else
                        {
                            _status = KitService.UpdateCopy(kit, file.Path);
                        }
                    }
                    if (rowHit.Hovered())
                        Gui.Tooltip(file.Path);
                }
            }
            if (files.FirstOrDefault(f => string.Equals(f.Path, _assetSelected, StringComparison.OrdinalIgnoreCase)) is KitAssetEntry picked)
                DrawAssetInfo(kit, picked);
        }

        private static void DrawAssetInfo(Kit kit, KitAssetEntry file)
        {
            using var card = Gui.Card("##asset_info", Path.GetFileName(file.Path), Icon.Info, null, Style.Color(StyleColor.Icon));
            if (!card.IsOpen)
                return;
            KitCopyStatus? status = KitService.CopyStatus(kit, file.Path);
            string target = KitService.CopyTargetOf(kit, file.Path);
            Gui.PropertyLabel("Embedded Path", file.Path);
            Gui.PropertyLabel("File GUID", file.Guid);
            Gui.PropertyLabel("In Use", status is null ? kit.RelRoot + "/" + file.Path : target);
            Gui.PropertyLabel("Copy Target", status is null ? target + " (not copied)" : target);
            Gui.PropertyLabel("Origin", status is null || !kit.Entry.Copies.TryGetValue(file.Path, out KitCopy? copy) ? "None"
                : $"{kit.Name} {copy.Version} · hash {(status is KitCopyStatus.Edited or KitCopyStatus.BothChanged ? "differs" : "matches")}");
            using var note = Gui.Canvas("##asset_note", new Vector2(0.0f, 20.0f));
            note.Draw.Text(new Vector2(0.0f, 3.0f), Style.Color(StyleColor.TextDim), KitGui.Fit(status is null
                ? "Copying writes the file and an .xmd with this GUID to the target. References keep working."
                : "The copy has this GUID, so every reference uses it. Read-only removes the copy.", note.Bounds.Width));
        }

        private void SwitchToReadOnly(Kit kit, string path, KitCopyStatus status)
        {
            _assetSelected = path;
            if (status is KitCopyStatus.Edited or KitCopyStatus.BothChanged)
            {
                _switchPath = path;
                _openSwitch = true;
                return;
            }
            _status = KitService.Discard(kit, path);
        }

        private void DrawSwitchDialog()
        {
            const string id = "Switch to Read-only##kit_switch";
            if (_openSwitch)
            {
                _openSwitch = false;
                Gui.OpenPopup(id);
            }
            using var modal = Gui.Modal(id, "Switch to Read-only", new Vector2(440.0f, 0.0f));
            if (!modal.IsOpen || _selected is null || KitService.Find(_selected) is not Kit kit || _switchPath is not string path)
                return;
            using (var text = Gui.Canvas("##switch_text", new Vector2(0.0f, 22.0f)))
                text.Draw.Text(new Vector2(0.0f, 3.0f), Style.Color(StyleColor.Text), KitGui.Fit($"{KitService.CopyTargetOf(kit, path)} has changes that aren't in the kit.", text.Bounds.Width));
            if (ChoiceRow("##switch_discard", "Discard My Copy", "Delete the copy. References use the kit's file again."))
            {
                _status = KitService.Discard(kit, path);
                Gui.ClosePopup();
            }
            if (ChoiceRow("##switch_detach", "Keep as My Asset", "The copy gets a new GUID and no origin. References stay on the kit's file."))
            {
                _status = KitService.KeepAsMine(kit, path) ?? $"{KitService.CopyTargetOf(kit, path)} is now your own asset with a new GUID. The kit file is read-only again.";
                Gui.ClosePopup();
            }
            using var buttons = Gui.Canvas("##switch_buttons", new Vector2(0.0f, 28.0f));
            if (ToggleButton.Draw(buttons.Draw, "##switch_cancel", Rect.FromXYWH(buttons.Bounds.Width - 80.0f, 6.0f, 80.0f, 22.0f), Icon.None, null, "Cancel", null, null, false, true, ToggleDot.None).Clicked()
                || Gui.KeyPressed(Key.Escape, false))
                Gui.ClosePopup();
        }

        private static bool ChoiceRow(string id, string title, string detail)
        {
            using var canvas = Gui.Canvas(id, new Vector2(0.0f, 44.0f));
            Rect rect = Rect.FromXYWH(0.0f, 2.0f, canvas.Bounds.Width, 40.0f);
            Result hit = Gui.HitArea(id + "_hit", rect);
            canvas.Draw.RectFilled(rect, hit.Hovered() ? Style.Color(StyleColor.ButtonHover) : Style.Color(StyleColor.Button), 2.0f);
            using (Gui.Font(FontStyle.Bold))
                canvas.Draw.Text(new Vector2(8.0f, 5.0f), Style.Color(StyleColor.Text), title);
            canvas.Draw.Text(new Vector2(8.0f, 22.0f), Style.Color(StyleColor.TextDim), KitGui.Fit(detail, rect.Width - 16.0f));
            return hit.Clicked();
        }

        private void DrawCompareDialog()
        {
            const string id = "Compare##kit_compare";
            if (_openCompare)
            {
                _openCompare = false;
                Gui.OpenPopup(id);
            }
            using var modal = Gui.Modal(id, "Compare", new Vector2(560.0f, 0.0f));
            if (!modal.IsOpen || _selected is null || KitService.Find(_selected) is not Kit kit || _comparePath is not string path)
                return;
            string mine = ProjectService.Current is { } project ? Path.Combine(project.Root, KitService.CopyTargetOf(kit, path).Replace('/', Path.DirectorySeparatorChar)) : string.Empty;
            string theirs = Path.Combine(kit.RootFull, path.Replace('/', Path.DirectorySeparatorChar));
            using (var canvas = Gui.Canvas("##compare_cols", new Vector2(0.0f, 70.0f)))
            {
                Painter draw = canvas.Draw;
                float half = MathF.Floor(canvas.Bounds.Width * 0.5f);
                foreach ((float x, string title, string file) in new[] { (0.0f, "Your copy", mine), (half + 6.0f, $"{kit.Name} {kit.Version}", theirs) })
                {
                    draw.RectFilled(Rect.FromXYWH(x, 0.0f, half - 6.0f, 66.0f), new Color32(29, 29, 29, 255), 3.0f);
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(x + 8.0f, 6.0f), Style.Color(StyleColor.Text), title);
                    FileInfo info = new(file);
                    using (Gui.Font(FontStyle.Mono))
                        draw.Text(new Vector2(x + 8.0f, 25.0f), Style.Color(StyleColor.TextDim), KitGui.Fit(Path.GetFileName(file), half - 22.0f));
                    draw.Text(new Vector2(x + 8.0f, 43.0f), Style.Color(StyleColor.TextDim),
                        info.Exists ? $"{info.Length / 1024.0f:F1} KB · {info.LastWriteTime:yyyy-MM-dd HH:mm}" : "Missing");
                }
            }
            using var buttons = Gui.Canvas("##compare_buttons", new Vector2(0.0f, 28.0f));
            Painter b = buttons.Draw;
            float width = buttons.Bounds.Width;
            if (ToggleButton.Draw(b, "##cmp_mine", Rect.FromXYWH(0.0f, 6.0f, 96.0f, 22.0f), Icon.None, null, "Keep Mine", null, "Keep your copy and stop flagging the kit's version", false, true, ToggleDot.None).Clicked())
            {
                KitService.KeepMine(kit, path);
                Gui.ClosePopup();
            }
            if (ToggleButton.Draw(b, "##cmp_theirs", Rect.FromXYWH(100.0f, 6.0f, 96.0f, 22.0f), Icon.None, null, "Take Kit's", null, "Replace your copy with the kit's version", false, true, ToggleDot.None).Clicked())
            {
                _status = KitService.UpdateCopy(kit, path);
                Gui.ClosePopup();
            }
            if (ToggleButton.Draw(b, "##cmp_detach", Rect.FromXYWH(200.0f, 6.0f, 80.0f, 22.0f), Icon.None, null, "Detach", null, "Keep your copy as your own asset with a new GUID", false, true, ToggleDot.None).Clicked())
            {
                _status = KitService.KeepAsMine(kit, path);
                Gui.ClosePopup();
            }
            if (ToggleButton.Draw(b, "##cmp_cancel", Rect.FromXYWH(width - 80.0f, 6.0f, 80.0f, 22.0f), Icon.None, null, "Cancel", null, null, false, true, ToggleDot.None).Clicked()
                || Gui.KeyPressed(Key.Escape, false))
                Gui.ClosePopup();
        }

        // ------------------------------------------------------------
        // Conflicts with Assets
        // ------------------------------------------------------------

        private static void DrawConflicts(Kit kit)
        {
            IReadOnlyList<(string KitPath, string UsedInstead)> rows = KitService.ConflictRows(kit);
            using var card = Gui.Card("##kit_conf", "Conflicts with Assets", Icon.Warning, null, KitGui.WarnColor);
            if (!card.IsOpen)
                return;
            using var canvas = Gui.Canvas("##conf_table", new Vector2(0.0f, 24.0f * (rows.Count + 1)));
            Painter draw = canvas.Draw;
            float width = canvas.Bounds.Width;
            float usedX = MathF.Round(width * 0.34f);
            float actionsX = MathF.Round(width * 0.72f);
            draw.Text(new Vector2(4.0f, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Kit File");
            draw.Text(new Vector2(usedX, KitGui.TextY(0.0f, 24.0f)), Style.Color(StyleColor.TextDim), "Used Instead");
            draw.Line(new Vector2(0.0f, 23.5f), new Vector2(width, 23.5f), Style.Color(StyleColor.Border));
            for (int i = 0; i < rows.Count; i++)
            {
                (string kitPath, string usedInstead) = rows[i];
                float y = 24.0f * (i + 1);
                if (i % 2 == 1)
                    draw.RectFilled(Rect.FromXYWH(0.0f, y, width, 24.0f), new Color32(255, 255, 255, 6));
                using (Gui.Font(FontStyle.Mono))
                {
                    draw.Text(new Vector2(4.0f, KitGui.TextY(y, 24.0f)), Style.Color(StyleColor.Text), KitGui.Fit(kitPath, usedX - 10.0f));
                    draw.Text(new Vector2(usedX, KitGui.TextY(y, 24.0f)), KitGui.OkColor, KitGui.Fit(usedInstead, actionsX - usedX - 6.0f));
                }
                float revealWidth = MathF.Max(Gui.MeasureText("Reveal Both").x + 14.0f, (width - actionsX) * 0.58f);
                if (ToggleButton.Draw(draw, "##conf_reveal" + i, Rect.FromXYWH(actionsX, y + 3.0f, revealWidth, 18.0f), Icon.None, null, "Reveal Both", null,
                    "Select both files in the Navigator", false, true, ToggleDot.None).Clicked())
                {
                    Selection.Set(new AssetRef(kit.RelRoot + "/" + kitPath), new AssetRef(usedInstead));
                    Subsystem.Get<Tools>()?.OpenPanel(typeof(NavigatorPanel));
                }
                if (ToggleButton.Draw(draw, "##conf_ignore" + i, Rect.FromXYWH(actionsX + revealWidth + 4.0f, y + 3.0f, MathF.Max(width - actionsX - revealWidth - 4.0f, 40.0f), 18.0f), Icon.None, null, "Ignore", null,
                    "Stop warning about this conflict", false, true, ToggleDot.None).Clicked())
                    KitService.IgnoreConflict(kit, kitPath);
            }
        }

        // ------------------------------------------------------------
        // Hook: XG_UI_TEST_KITS=open[:select=<id>][:tab=<section id>][:filter=<name>][:create[=<name>][:dest=<path, | for :>][:ok|:cancel]]
        //   [:import=<path, | for :>[:me[:copied]|:project][:ok]][:folder=<path, | for :>[:me|:project][:ok|:cancel]][:menu][:copy=<kit path>][:export]
        //   [:conflicts][:pause][:apply][:remove][:switch=<times>][:asset=<kit path>]
        // ------------------------------------------------------------

        private void TickHook()
        {
            _hook ??= Environment.GetEnvironmentVariable("XG_UI_TEST_KITS") ?? string.Empty;
            if (_hook.Length == 0)
                return;
            int frame = ++_hookFrame;
            string[] parts = _hook.Split(':');
            string Value(string key) => parts.FirstOrDefault(p => p.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..] ?? string.Empty;
            if (frame == 20)
            {
                if (Value("select") is { Length: > 0 } select)
                    Select(select);
                if (Value("tab") is { Length: > 0 } tab)
                    _tab = tab;
                if (Enum.TryParse(Value("filter"), true, out Filter filter))
                    _filter = filter;
                if (Value("asset") is { Length: > 0 } asset)
                    _assetSelected = asset;
                if (parts.Contains("conflicts"))
                    ShowConflicts();
                if (Value("create") is { Length: > 0 } name)
                {
                    _create.Open();
                    _create.HookName = name;
                }
                else if (parts.Contains("create"))
                {
                    _create.Open();
                }
                if (Value("dest") is { Length: > 0 } dest)
                    _create.HookDestination = dest.Replace('|', ':');
                if (Value("import") is { Length: > 0 } import)
                    _import.Open(Path.GetFullPath(import.Replace('|', ':')));
                if (parts.Contains("me") || parts.Contains("project"))
                    _import.HookUser = _folder.HookUser = parts.Contains("me");
                _import.HookCopy = parts.Contains("copied");
                _hookMenu = parts.Contains("menu");
                if (Value("folder") is { Length: > 0 } folder)
                    _folder.Open(Path.GetFullPath(folder.Replace('|', ':')));
                if (parts.Contains("pause") && _selected is not null && KitService.Find(_selected) is Kit paused)
                    DraftOf(paused).Enabled = !paused.Enabled;
                if (parts.Contains("remove") && _selected is not null && KitService.Find(_selected) is Kit removed)
                    ConfirmRemove(removed);
            }
            if (frame == 90)
            {
                if (parts.Contains("ok"))
                {
                    _create.HookAnswer = true;
                    _import.HookAnswer = true;
                    _folder.HookAnswer = true;
                }
                else if (parts.Contains("cancel"))
                {
                    _create.HookAnswer = false;
                    _import.HookAnswer = false;
                    _folder.HookAnswer = false;
                }
                if (_selected is not null && KitService.Find(_selected) is Kit kit)
                {
                    if (Value("copy") is { Length: > 0 } copy)
                        Debug.Log($"[Kits] Copy {copy}: {KitService.Copy(kit, copy) ?? "done"}");
                    if (parts.Contains("export"))
                        Debug.Log($"[Kits] Export {kit.Id}: {KitService.ExportDlls(kit, out string folder) ?? "done"} ({folder})");
                }
                if (parts.Contains("apply"))
                    Apply();
            }
            if (int.TryParse(Value("switch"), out int switches) && frame >= 200 && frame % 100 == 0 && frame < 200 + switches * 100
                && _selected is not null && KitService.Find(_selected) is Kit switched)
            {
                DraftOf(switched).Enabled = !switched.Enabled;
                Apply();
                Debug.Log($"[Kits] Switched {switched.Id}: {KitService.Find(switched.Id)?.State}");
            }
            if (frame == 120)
            {
                Kit? kit = _selected is null ? null : KitService.Find(_selected);
                Debug.Log($"[Kits] Panel: {KitService.Kits.Count} kit(s) [{string.Join(", ", KitService.Kits.Select(k => $"{k.Id} {k.Entry.Type} {k.Platform} {k.State}"))}], " +
                    $"selected {kit?.Id ?? "none"}, tab {_tab}, filter {_filter}, conflicts {KitService.ConflictCount}, dirty {IsDirty}, " +
                    $"editor kit assemblies [{string.Join(", ", KitService.AssemblyNames(true))}], runtime [{string.Join(", ", KitService.AssemblyNames(false))}]");
            }
        }
    }
}
