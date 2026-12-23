// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Control Profile Editor as a mountable control, laid out like the Archetype Editor: a header strip; the left
    // column (Tools, Controls, Tags) behind a splitter; the Bindings and Live Value cards; the side tabs (All, Path,
    // Interaction, Processors); the selected binding's cards on the right, behind a second splitter. OnCompactGUI is the
    // one-column Inspector layout.
    public sealed class ControlProfileEditorView
    {
        public const float DefaultLeftWidth = 250.0f;
        public const float DefaultRightWidth = 300.0f;
        private const float RowHeight = 22.0f;
        private const float TabsWidth = 30.0f;
        private const float SplitterWidth = 6.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;

        public static readonly Color32 KeyboardColor = new(150, 190, 240, 255);
        public static readonly Color32 MouseColor = new(240, 200, 120, 255);
        public static readonly Color32 GamepadColor = new(150, 220, 150, 255);

        private static readonly string[] _tabNames = { "All", "Path", "Interaction", "Processors" };
        private static readonly Icon[] _tabIcons = { Icon.Cards, Icon.Link, Icon.Hand, Icon.Effects };
        private static readonly string[] _schemeLabels = { "Any", "Keyboard and Mouse", "Gamepad" };
        private static readonly string[] _interactionLabels = { "Default", "Press", "Hold", "Tap", "Double Tap" };
        private static readonly string[] _compositeLabels = { "2D Composite", "1D Composite" };
        public const string BindingSource = "controls.binding";
        public const string PartSource = "controls.part";
        public const string BindingsSource = "controls.bindings";
        private static List<string>? _pathItems;
        private static List<(string Text, ControlPath Path)>? _listenPaths;

        private readonly string _id;
        private readonly TagField _tags;
        private readonly TextBuffer _processors = new(256);
        private readonly TextBuffer _compositeName = new(64);
        private readonly HashSet<ControlBinding> _folded = new(ReferenceEqualityComparer.Instance);
        private readonly List<(int Binding, int Part)> _rows = new();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private ListState _controlsList;
        private ListState _bindingsList;
        private string? _control;
        private int _binding = -1;
        private int _part = -1;
        private int _scheme;
        private bool _compact;
        private object? _fieldsFor;
        private int _fieldsVersion = -1;
        private ControlEntryRuntime? _live;
        private (object? Driver, string? Control, int Version) _liveFor;
        private ControlValue _liveValue;
        private (string Control, int Binding, int Part)? _listen;
        private int _listenFrames;
        private ControlProfileDriver? _shown;
        private bool _openEnumPopup;
        private bool _enumListOpen;
        private bool _focusEnumSearch;
        private readonly TextBuffer _enumSearch = new(64);
        private readonly ContextMenuHost _menu;

        public ControlProfileEditorView(string id)
        {
            _id = id;
            _tags = new TagField("##" + id + "_tags", TagFieldMode.Asset);
            _menu = new ContextMenuHost("##" + id + "_bindings_menu");
        }

        // The binding Copy Binding took, shared by every view.
        public static ControlBinding? Clipboard { get; private set; }

        // Set by the host each frame: the keyboard shortcuts of the Bindings list (Ctrl+D, Ctrl+C, Ctrl+V, Del) run only then.
        public bool KeysEnabled { get; set; }

        public ControlProfileDriver? Driver { get; set; }
        public int Tab { get; set; }
        public float LeftWidth { get; set; } = DefaultLeftWidth;
        public float RightWidth { get; set; } = DefaultRightWidth;
        public string? SelectedControl => _control;
        public bool IsListening => _listen is not null;

        // Raised after Save as, with the new path (hosts follow it).
        public event Action<string>? SavedAs;

        public bool SelectControl(string name)
        {
            if (Driver?.ControlNames().Contains(name) != true)
                return false;
            _control = name;
            _binding = -1;
            _part = -1;
            return true;
        }

        public void SelectBinding(int index, int part = -1)
        {
            _binding = index;
            _part = part;
        }

        public static string InteractionLabel(ControlInteraction interaction) => _interactionLabels[Math.Clamp((int)interaction, 0, _interactionLabels.Length - 1)];

        public static void Copy(ControlBinding binding)
        {
            Clipboard = binding.Clone();
            Debug.Log($"[Controls] Copied {binding.DisplayName}");
        }

        // Inserts the copied binding at index (-1 = the end) and selects it.
        public void Paste(string control, int index)
        {
            if (Driver is not { } driver || Clipboard is not { } binding)
                return;
            SelectBinding(driver.InsertBinding(control, index, binding));
        }

        public void Listen(string control, int binding, int part)
        {
            SelectBinding(binding, part);
            StartListen(control, binding, part);
        }

        // Selects the binding (or part) and shows its Path card.
        public void EditPath(int binding, int part)
        {
            SelectBinding(binding, part);
            if (Tab != 0)
                Tab = 1;
        }

        public void Move(string control, int binding, int offset)
        {
            if (Driver is not { } driver || driver.Entry(control) is not { } entry)
                return;
            driver.MoveBinding(control, binding, offset);
            SelectBinding(Math.Clamp(binding + offset, 0, entry.Bindings.Count - 1));
        }

        public void Remove(string control, int binding)
        {
            if (Driver is not { } driver)
                return;
            driver.RemoveBinding(control, binding);
            if (_binding >= binding)
                SelectBinding(Math.Max(_binding - 1, driver.Entry(control)?.Bindings.Count > 0 ? 0 : -1));
        }

        public void ResetToDefaults(string control)
        {
            Driver?.ResetToDefaults(control);
            SelectBinding(-1);
        }

        public void AddBinding(string control)
        {
            if (Driver is not { } driver)
                return;
            driver.AddBinding(control, new ControlBinding { Type = ControlBindingType.Button });
            Listen(control, driver.Entry(control)!.Bindings.Count - 1, -1);
        }

        public void AddComposite(string control, bool twoD)
        {
            if (Driver is not { } driver)
                return;
            driver.AddComposite(control, twoD);
            SelectBinding(driver.Entry(control)!.Bindings.Count - 1, 0);
        }

        public void SetAllFolded(bool folded)
        {
            _folded.Clear();
            if (folded && _control is not null && Driver?.Entry(_control) is { } entry)
                foreach (ControlBinding binding in entry.Bindings.Where(b => b.IsComposite))
                    _folded.Add(binding);
        }

        // Opens the Control ID list under its field (tests).
        public void OpenControlIdList() => _openEnumPopup = true;

        // Opens a Bindings menu: on a binding (part -1), a composite part, or the list (binding -1).
        public void OpenBindingsMenu(int binding, int part, Vector2? position = null)
        {
            if (Driver is not { } driver || _control is null)
                return;
            string source = binding < 0 ? BindingsSource : part >= 0 ? PartSource : BindingSource;
            if (binding >= 0)
                SelectBinding(binding, part);
            ContextMenuContext context = new(source, new object[] { this, driver, new ControlBindingTarget(_control, binding, part) }, this);
            if (position is Vector2 at)
                _menu.Open(context, at);
            else
                _menu.Open(context);
        }

        public void OnGUI()
        {
            _compact = false;
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            ControlProfileDriver? driver = Driver;
            Prepare(driver);
            using (var top = Gui.ScrollArea("##cc_header", new Vector2(0.0f, 34.0f), ScrollAreaFlags.Padded))
            {
                if (top.IsOpen)
                {
                    FillBackground();
                    DrawHeader(driver);
                }
            }
            float bodyHeight = MathF.Max(Gui.AvailableSize.y, 120.0f);
            float total = Gui.AvailableSize.x;
            float left = Math.Clamp(LeftWidth, 160.0f, MathF.Max(total * 0.4f, 160.0f));
            using (Gui.Horizontal(0.0f))
            {
                using (var area = Gui.ScrollArea("##cc_left", new Vector2(left, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        DrawTools(driver);
                        DrawControls(driver);
                        DrawTags(driver);
                    }
                }
                if (Gui.SplitterVertical("##cc_split_left", ref left, 160.0f, MathF.Max(total * 0.4f, 160.0f)))
                    LeftWidth = left;
                Gui.Tooltip("Drag to resize the controls column");
                float rest = total - left - SplitterWidth;
                float center = MathF.Max(rest - RightWidth - TabsWidth - SplitterWidth, 220.0f);
                using (var area = Gui.ScrollArea("##cc_center", new Vector2(center, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        DrawSyncBanner(driver);
                        DrawBindings(driver);
                        DrawLive(driver);
                    }
                }
                if (Gui.SplitterVertical("##cc_split_right", ref center, 220.0f, MathF.Max(rest - TabsWidth - SplitterWidth - 220.0f, 220.0f)))
                    RightWidth = MathF.Max(rest - center - TabsWidth - SplitterWidth, 220.0f);
                Gui.Tooltip("Drag to resize the properties column");
                DrawTabs(TabEdge.Left, bodyHeight);
                using (var area = Gui.ScrollArea("##cc_right", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        DrawProperties(driver);
                    }
                }
            }
        }

        // The Inspector layout: title with the host's lock, Tools, Controls, Bindings, Live Value, the selected binding's
        // cards and Tags in one column, with the side tabs beside it.
        public void OnCompactGUI(ControlProfileDriver? driver, Action? drawLock)
        {
            if (!ReferenceEquals(driver, _shown))
            {
                _shown = driver;
                _control = null;
                _binding = -1;
                _part = -1;
                _listen = null;
                _folded.Clear();
            }
            Driver = driver;
            _compact = true;
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            Prepare(driver);
            bool tabs = driver is not null && driver.Error is null;
            bool stripRight = TabStrip.Detect(Gui.PanelPlacement) == PanelSide.Left;
            using (Gui.Horizontal(0.0f))
            {
                if (tabs && !stripRight)
                    DrawTabs(TabEdge.Left, size.y);
                using (var area = Gui.ScrollArea("##cc_compact", new Vector2(0.0f, size.y), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        DrawCompactTitle(driver, drawLock);
                        if (driver is null)
                            Gui.Label("Select a control profile (.xcc) to edit it.");
                        else if (driver.Error is not null)
                            Gui.Label(driver.Error);
                        else
                        {
                            DrawTools(driver);
                            DrawSyncBanner(driver);
                            DrawControls(driver);
                            DrawBindings(driver);
                            DrawLive(driver);
                            DrawProperties(driver);
                            DrawTags(driver);
                        }
                    }
                }
                if (tabs && stripRight)
                    DrawTabs(TabEdge.Right, size.y);
            }
        }

        private void Prepare(ControlProfileDriver? driver)
        {
            if (driver is null)
                return;
            List<string> names = driver.ControlNames();
            if (_control is null || !names.Contains(_control))
            {
                _control = names.FirstOrDefault();
                _binding = -1;
                _part = -1;
            }
            int count = _control is not null && driver.Entry(_control) is ControlEntry entry ? entry.Bindings.Count : 0;
            if (_binding >= count)
            {
                _binding = count - 1;
                _part = -1;
            }
            if (_binding < 0 && count > 0)
                _binding = 0;
            UpdateListen(driver);
        }

        private void FillBackground()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)),
                Style.Color(_compact ? StyleColor.HeaderBg : StyleColor.ToolbarBg));
        }

        // ------------------------------------------------------------
        // Header
        // ------------------------------------------------------------
        private static void DrawHeader(ControlProfileDriver? driver)
        {
            if (driver is null)
            {
                Gui.Label("Open a control profile (.xcc) to edit it.");
                return;
            }
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                DrawTitleIcons(driver);
                using (Gui.Font(FontStyle.Mono))
                {
                    Vector2 size = Gui.MeasureText(driver.Path);
                    using var path = Gui.Canvas("##path", new Vector2(size.x + 4.0f, 18.0f));
                    path.Draw.Text(new Vector2(0.0f, MathF.Round(9.0f - size.y * 0.5f)), Style.Color(StyleColor.TextDim), driver.Path);
                }
                Gui.FlexibleSpace();
                List<string> problems = driver.Problems();
                if (problems.Count > 0)
                {
                    using (var warn = Gui.Canvas("##problems_icon", new Vector2(16.0f, 18.0f)))
                        warn.Draw.Icon(Icon.Warning, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.IconWarning));
                    Gui.Label($"{problems.Count} problem(s)");
                    Gui.Tooltip(string.Join("\n", problems));
                }
            }
        }

        private static void DrawTitleIcons(ControlProfileDriver driver)
        {
            using (var icon = Gui.Canvas("##icon", new Vector2(16.0f, 18.0f)))
                icon.Draw.Icon(Icon.Game, new Vector2(8.0f, 9.0f), 14.0f, AssetIndex.ControlProfileColor);
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(driver.Name);
            if (driver.HasPendingChanges)
            {
                using (var dot = Gui.Canvas("##unsaved", new Vector2(8.0f, 18.0f)))
                    dot.Draw.CircleFilled(new Vector2(4.0f, 9.0f), 3.5f, Style.Color(StyleColor.IconWarning));
                Gui.Tooltip("Unsaved changes");
            }
            MaterialEditorView.DrawStatusChip(driver.Guid);
        }

        private static void DrawCompactTitle(ControlProfileDriver? driver, Action? drawLock)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                if (driver is null)
                {
                    using (Gui.Font(FontStyle.Bold))
                        Gui.Label("Control Profile");
                }
                else
                {
                    DrawTitleIcons(driver);
                    List<string> problems = driver.Problems();
                    if (problems.Count > 0)
                    {
                        using (var warn = Gui.Canvas("##problems", new Vector2(16.0f, 18.0f)))
                            warn.Draw.Icon(Icon.Warning, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.IconWarning));
                        Gui.Tooltip(string.Join("\n", problems));
                    }
                }
                Gui.FlexibleSpace();
                drawLock?.Invoke();
            }
            if (driver is null)
                return;
            using (Gui.Font(FontStyle.Mono))
            {
                Vector2 size = Gui.MeasureText(driver.Path);
                using var path = Gui.Canvas("##path", new Vector2(0.0f, size.y + 2.0f));
                path.Draw.Text(new Vector2(0.0f, 1.0f), Style.Color(StyleColor.TextDim), driver.Path);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        // ------------------------------------------------------------
        // Tools
        // ------------------------------------------------------------
        private void DrawTools(ControlProfileDriver? driver)
        {
            using (Gui.Card("##cc_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon)))
            {
                bool usable = driver is { Error: null };
                bool dirty = driver?.HasPendingChanges == true;
                bool hasControl = usable && _control is not null;
                bool canRemove = hasControl && (_binding >= 0 || driver!.IsOrphan(_control!));
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
                float half = width * 0.5f;
                float step = RowHeight + 2.0f;
                int rows = _compact ? 5 : 4;
                using var canvas = Gui.Canvas("##cc_tool_buttons", new Vector2(width, step * rows));
                Painter draw = canvas.Draw;
                float y = 0.0f;
                bool save = ToggleButton.Draw(draw, "##save", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Save, null, "Save", null,
                    dirty ? "Write the profile and rebuild it" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked();
                bool revert = ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.None, null, "Revert", null,
                    "Drop the unsaved changes", false, dirty, ToggleDot.None).Clicked();
                y += step;
                bool saveAs = ToggleButton.Draw(draw, "##save_as", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.File, null, "Save As...", null,
                    "Save a copy and edit it", false, usable, ToggleDot.None).Clicked();
                y += step;
                bool add = ToggleButton.Draw(draw, "##add_binding", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Plus, null, "Add Binding", null,
                    "Add a binding to the selected control and listen for the first input", false, hasControl, ToggleDot.None).Clicked();
                bool addComposite = ToggleButton.Draw(draw, "##add_composite", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Move, null,
                    "Add Composite", null, "Add a 2D composite (Up, Down, Left, Right) to the selected control", false, hasControl, ToggleDot.None).Clicked();
                y += step;
                bool remove = ToggleButton.Draw(draw, "##remove", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.Trash, null, "Remove", null,
                    _binding >= 0 ? "Remove the selected binding" : "Remove the selected orphan control", false, canRemove, ToggleDot.None).Clicked();
                bool open = false;
                if (_compact)
                {
                    y += step;
                    open = ToggleButton.Draw(draw, "##open_editor", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.Game, AssetIndex.ControlProfileColor,
                        "Open in Control Profile Editor", null, "Edit the profile in the Control Profile Editor", false, usable, ToggleDot.None).Clicked();
                }
                if (driver is not null)
                {
                    if (open)
                        ControlProfileEditorPanel.Open(driver.Path);
                    else
                        RunTool(driver, save, revert, saveAs, add, addComposite, remove);
                }
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private void RunTool(ControlProfileDriver driver, bool save, bool revert, bool saveAs, bool add, bool addComposite, bool remove)
        {
            bool dirty = driver.HasPendingChanges;
            if (save && dirty)
                driver.Apply();
            else if (revert && dirty)
                driver.Revert();
            else if (saveAs)
                OpenSaveAs(driver);
            else if ((add || addComposite) && _control is not null)
            {
                if (add)
                    AddBinding(_control);
                else
                    AddComposite(_control, true);
            }
            else if (remove && _control is not null)
            {
                if (_binding >= 0)
                {
                    if (_part >= 0 && driver.Entry(_control)?.Bindings[_binding] is { IsComposite: true } composite)
                    {
                        composite.Parts[_part] = string.Empty;
                        driver.Changed();
                    }
                    else
                    {
                        driver.RemoveBinding(_control, _binding);
                        _binding--;
                        _part = -1;
                    }
                }
                else if (driver.IsOrphan(_control))
                {
                    driver.RemoveControl(_control);
                    _control = null;
                }
            }
        }

        private void DrawControls(ControlProfileDriver? driver)
        {
            using var card = Gui.Card("##cc_controls", "Controls", Icon.Game, null, Style.Color(StyleColor.Icon));
            if (driver is null || driver.Error is not null)
                return;
            string enumLabel = driver.Enum?.Name ?? (driver.EnumName.Length > 0 ? ControlProfileAsset.ShortName(driver.EnumName) + " (missing)" : "No enum");
            DrawControlIdField(driver, enumLabel);
            List<string> names = driver.ControlNames();
            _controlsList.Count = names.Count;
            _controlsList.RowHeight = RowHeight;
            _controlsList.Flags = ListFlags.None;
            float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
            using ListScope list = Gui.List("##cc_control_rows", ref _controlsList, new Vector2(0.0f, MathF.Min(MathF.Max(names.Count, 1), 14) * RowHeight + 4.0f));
            if (!list.IsOpen)
                return;
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            for (int i = _controlsList.First; i < _controlsList.Last && i < names.Count; ++i)
            {
                string name = names[i];
                bool selected = name == _control;
                using ListRowScope row = Gui.ListRow(i, selected);
                if (row.Clicked && !selected)
                {
                    _control = name;
                    _binding = -1;
                    _part = -1;
                }
                Painter draw = row.Draw;
                if (selected)
                    EditorStyle.SelectionBar(draw, 0.0f, RowHeight);
                bool orphan = driver.IsOrphan(name);
                int count = driver.Entry(name)?.Bindings.Count ?? 0;
                if (orphan)
                    draw.Icon(Icon.Link, new Vector2(12.0f, RowHeight * 0.5f), 12.0f, Style.Color(StyleColor.TextDim));
                else if (count == 0)
                    draw.Icon(Icon.Warning, new Vector2(12.0f, RowHeight * 0.5f), 12.0f, Style.Color(StyleColor.IconWarning));
                else
                    draw.Icon(Icon.Game, new Vector2(12.0f, RowHeight * 0.5f), 12.0f, AssetIndex.ControlProfileColor);
                Color32 text = orphan ? Style.Color(StyleColor.TextDim) : selected ? Style.Color(StyleColor.TextSelected) : Style.Color(StyleColor.Text);
                draw.Text(new Vector2(24.0f, textY), text, name);
                string countText = orphan ? "orphan" : count.ToString();
                float chipWidth = Gui.MeasureText(countText).x + 10.0f;
                Chip(draw, width - chipWidth - 12.0f, textY - 1.0f, countText, Style.Color(StyleColor.SegmentBg),
                    count == 0 && !orphan ? Style.Color(StyleColor.IconWarning) : Style.Color(StyleColor.TextDim));
            }
        }

        private void DrawTags(ControlProfileDriver? driver)
        {
            if (driver is null || ProjectService.Assets is not { } assets)
                return;
            Gui.Space(EditorStyle.BarGap);
            using (Gui.Card("##cc_tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                _tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
        }

        // ------------------------------------------------------------
        // Sync banner
        // ------------------------------------------------------------
        private static void DrawSyncBanner(ControlProfileDriver? driver)
        {
            if (driver is null || driver.Error is not null)
                return;
            string? message = null;
            if (driver.Enum is null)
                message = driver.EnumName.Length == 0
                    ? "This profile names no enum. Use Change Control ID next to the enum name to pick one."
                    : $"{driver.EnumName} isn't in the loaded scripts. The bindings are kept; build the scripts or use Change Control ID.";
            else if (driver.LastSync is { Changed: true } sync && driver.HasPendingChanges)
            {
                List<string> parts = new();
                if (sync.Added.Count > 0)
                    parts.Add($"added {string.Join(", ", sync.Added)}");
                if (sync.Renamed.Count > 0)
                    parts.Add($"renamed {string.Join(", ", sync.Renamed.Select(r => $"{r.From} to {r.To}"))}");
                message = $"Synced with {driver.Enum.Name}: {string.Join("; ", parts)}. Save to keep it.";
            }
            if (message is null)
                return;
            using (Gui.Card("##cc_sync", driver.Enum is null ? "Enum Missing" : "Synced with the Enum", Icon.Info, null, Style.Color(StyleColor.IconWarning)))
                Gui.Label(message);
            Gui.Space(EditorStyle.BarGap);
        }

        // ------------------------------------------------------------
        // Bindings
        // ------------------------------------------------------------
        private void DrawBindings(ControlProfileDriver? driver)
        {
            using var card = Gui.Card("##cc_bindings", _control is null ? "Bindings" : $"Bindings: {_control}", Icon.Link, null, Style.Color(StyleColor.Icon));
            bool headerMenu = Gui.TakeCardRightClick();
            _menu.OnGUI();
            if (driver is null || driver.Error is not null || _control is null)
                return;
            if (headerMenu)
                OpenBindingsMenu(-1, -1);
            UpdateBindingKeys(driver, _control);
            DrawSchemeSegment();
            ControlEntry? entry = driver.Entry(_control);
            _rows.Clear();
            if (entry is not null)
            {
                for (int i = 0; i < entry.Bindings.Count; i++)
                {
                    ControlBinding binding = entry.Bindings[i];
                    if (!SchemeShown(binding))
                        continue;
                    _rows.Add((i, -1));
                    if (binding.IsComposite && !_folded.Contains(binding))
                        for (int p = 0; p < binding.Parts.Length; p++)
                            _rows.Add((i, p));
                }
            }
            if (_rows.Count == 0)
            {
                Gui.Label(entry is null || entry.Bindings.Count == 0
                    ? $"{_control} has no bindings. Add Binding listens for the first input, or right-click here."
                    : "No bindings for this scheme.");
                if ((Gui.HitArea("##cc_empty_bindings", Gui.ItemRect) & Result.RightClicked) != 0)
                    OpenBindingsMenu(-1, -1);
                return;
            }
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            _bindingsList.Count = _rows.Count;
            _bindingsList.RowHeight = RowHeight;
            _bindingsList.Flags = ListFlags.None;
            using ListScope list = Gui.List("##cc_binding_rows", ref _bindingsList, new Vector2(0.0f, MathF.Min(_rows.Count, 16) * RowHeight + 4.0f));
            if (!list.IsOpen)
                return;
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            for (int r = _bindingsList.First; r < _bindingsList.Last && r < _rows.Count; ++r)
            {
                (int index, int part) = _rows[r];
                ControlBinding binding = entry!.Bindings[index];
                bool selected = index == _binding && part == _part;
                int depth = part >= 0 ? 1 : 0;
                bool group = part < 0 && binding.IsComposite;
                TreeRowFlags flags = (group ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                    | (group && !_folded.Contains(binding) ? TreeRowFlags.Expanded : TreeRowFlags.None)
                    | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);
                using TreeRowScope row = Gui.TreeRow(r, depth, flags);
                if (row.Toggled || (row.DoubleClicked && group))
                {
                    if (!_folded.Remove(binding))
                        _folded.Add(binding);
                }
                else if (row.Clicked)
                {
                    _binding = index;
                    _part = part;
                }
                if ((row.Interaction & Result.RightClicked) != 0)
                    OpenBindingsMenu(index, part);
                Painter draw = row.Draw;
                float origin = TreeArrowOffset + depth * TreeIndent;
                if (selected)
                    EditorStyle.SelectionBar(draw, -origin, RowHeight);
                if (group)
                    draw.RectFilled(Rect.FromXYWH(-origin, 0.0f, 2.0f, RowHeight), new Color32(110, 150, 220, 255));
                string path = part >= 0 ? binding.Parts[part] : binding.Path;
                (Icon icon, Color32 color) = group
                    ? (binding.Type == ControlBindingType.Composite2D ? Icon.Move : Icon.Split, new Color32(140, 170, 230, 255))
                    : DeviceIcon(path);
                draw.Icon(icon, new Vector2(7.0f, RowHeight * 0.5f), 13.0f, color);
                string label = part >= 0
                    ? $"{PartName(binding, part)}: {(path.Length > 0 ? path : "(none)")}"
                    : group ? binding.DisplayName : (path.Length > 0 ? path : "(listening...)");
                bool listening = _listen is { } l && l.Binding == index && l.Part == part && l.Control == _control;
                if (listening)
                    label = part >= 0 ? $"{PartName(binding, part)}: press a control..." : "Press a control... (Esc cancels)";
                Color32 textColor = listening ? Style.Color(StyleColor.Accent)
                    : (part >= 0 && path.Length == 0) || (!group && part < 0 && path.Length == 0) ? Style.Color(StyleColor.TextDim)
                    : selected ? Style.Color(StyleColor.TextSelected) : Style.Color(StyleColor.Text);
                using (Gui.Font(group ? FontStyle.Bold : FontStyle.Default))
                    draw.Text(new Vector2(18.0f, textY), textColor, label);
                if (part >= 0)
                    continue;
                float nameEnd;
                using (Gui.Font(group ? FontStyle.Bold : FontStyle.Default))
                    nameEnd = 18.0f + Gui.MeasureText(label).x + 8.0f;
                float right = width - origin - 14.0f;
                ControlScheme scheme = EffectiveScheme(binding);
                (string Text, Color32 Fill, Color32 Color)[] chips =
                {
                    (TypeLabel(binding.Type), Style.Color(StyleColor.SegmentBg), Style.Color(StyleColor.TextDim)),
                    (scheme == ControlScheme.Any ? string.Empty : scheme == ControlScheme.Gamepad ? "Gamepad" : "KB+M", Style.Color(StyleColor.SegmentBg),
                        scheme == ControlScheme.Gamepad ? GamepadColor : KeyboardColor),
                    (driver.IsDefault(_control, binding) ? "default" : string.Empty, new Color32(46, 70, 52, 255), new Color32(150, 210, 160, 255)),
                };
                foreach ((string text, Color32 fill, Color32 ink) in chips)
                {
                    if (text.Length == 0)
                        continue;
                    float x = right - Gui.MeasureText(text).x - 10.0f;
                    if (x < nameEnd)
                        break;
                    right = x - 4.0f;
                    Chip(draw, x, textY - 1.0f, text, fill, ink);
                }
            }
        }

        private void UpdateBindingKeys(ControlProfileDriver driver, string control)
        {
            if (!KeysEnabled || _listen is not null || Gui.AnyItemActive)
                return;
            InputState input = Gui.InputState;
            if (input.WantTextInput || input.PopupOpen)
                return;
            bool ctrl = (Gui.KeyModifiers & KeyModifiers.Ctrl) != 0;
            ControlBinding? binding = driver.Entry(control) is { } entry && _binding >= 0 && _binding < entry.Bindings.Count ? entry.Bindings[_binding] : null;
            if (ctrl && Gui.KeyPressed(Key.V, false) && Clipboard is not null)
                Paste(control, binding is null ? -1 : _binding + 1);
            if (binding is null || _part >= 0)
                return;
            if (ctrl && Gui.KeyPressed(Key.D, false))
                SelectBinding(driver.DuplicateBinding(control, _binding));
            else if (ctrl && Gui.KeyPressed(Key.C, false))
                Copy(binding);
            else if (!ctrl && Gui.KeyPressed(Key.Delete, false))
                Remove(control, _binding);
        }

        // The Control ID field: the enum's namespace over its name, opening the list of [Controls] enums grouped by namespace.
        private void DrawControlIdField(ControlProfileDriver driver, string enumLabel)
        {
            const float height = 34.0f;
            float width = MathF.Max(Gui.AvailableSize.x, 80.0f);
            bool missing = driver.Enum is null;
            string space = driver.Enum?.Type.Namespace ?? NamespaceOf(driver.EnumName);
            bool clicked;
            Rect field;
            using (var canvas = Gui.Canvas("##control_id", new Vector2(width, height)))
            {
                field = canvas.Bounds;
                Painter draw = canvas.Draw;
                bool hovered = (canvas.Interaction & Result.Hovered) != 0;
                clicked = (canvas.Interaction & Result.Clicked) != 0;
                Rect box = Rect.FromXYWH(0.0f, 0.0f, width, height);
                draw.RectFilled(box, missing ? new Color32(70, 52, 34, 255) : hovered ? Style.Color(StyleColor.ButtonHover) : Style.Color(StyleColor.SegmentBg), 3.0f);
                if (_enumListOpen)
                    draw.Rect(box, Style.Color(StyleColor.Accent), 3.0f);
                draw.Icon(Icon.Game, new Vector2(14.0f, height * 0.5f), 14.0f, missing ? Style.Color(StyleColor.IconWarning) : AssetIndex.ControlProfileColor);
                float textRight = width - 22.0f;
                using (Gui.Font(FontStyle.Default, 11.0f))
                    draw.Text(new Vector2(28.0f, 3.0f), Style.Color(StyleColor.TextDim), Fit(space.Length > 0 ? space : "(no namespace)", textRight - 28.0f));
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(28.0f, 16.0f), missing ? Style.Color(StyleColor.IconWarning) : Style.Color(StyleColor.Text), Fit(enumLabel, textRight - 28.0f));
                if (driver.Enum is { Marked: false })
                {
                    const string hint = "add [Controls]";
                    float hintX = textRight - Gui.MeasureText(hint).x - 4.0f;
                    if (hintX > 28.0f + Gui.MeasureText(enumLabel).x + 12.0f)
                        draw.Text(new Vector2(hintX, 16.0f), Style.Color(StyleColor.IconWarning), hint);
                }
                float ax = width - 12.0f, ay = height * 0.5f;
                draw.TriangleFilled(new Vector2(ax - 4.0f, ay - 2.0f), new Vector2(ax + 4.0f, ay - 2.0f), new Vector2(ax, ay + 3.0f), Style.Color(StyleColor.TextDim));
            }
            Gui.Tooltip(driver.Enum is { Marked: false }
                ? $"Control ID: {driver.EnumName}\nThe enum lost its [Controls] attribute; add it back so the editor offers it"
                : driver.EnumName.Length > 0 ? $"Control ID: {driver.EnumName}\nClick to point the profile at another [Controls] enum" : "Pick the enum that names this profile's controls");
            Gui.Space(2.0f);
            if (clicked || _openEnumPopup)
            {
                _openEnumPopup = false;
                _enumSearch.Text = string.Empty;
                _focusEnumSearch = true;
                Gui.OpenPopup("cc_control_id");
            }
            Rect local = Gui.ItemRect;
            DrawControlIdList(driver, new Vector2(local.min.x, local.min.y - 2.0f), MathF.Max(width, 240.0f));
        }

        private void DrawControlIdList(ControlProfileDriver driver, Vector2 at, float width)
        {
            using var popup = Gui.Popup("cc_control_id", at, new Vector2(width, 0.0f), 6.0f);
            _enumListOpen = popup.IsOpen;
            if (!popup.IsOpen)
                return;
            if (_focusEnumSearch)
            {
                _focusEnumSearch = false;
                Gui.FocusNext();
            }
            Gui.SearchField("##cc_control_id_search", _enumSearch, 0.0f);
            string filter = _enumSearch.Text.Trim();
            List<ControlEnumInfo> enums = ControlEnums.Marked
                .Where(e => filter.Length == 0 || e.FullName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Type.Namespace ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (enums.Count == 0)
            {
                Gui.Label(ControlEnums.Marked.Count == 0 ? "Add [Controls] to an enum to use it here." : "No enum matches.");
                return;
            }
            const float header = 20.0f, item = 34.0f;
            List<(string? Header, ControlEnumInfo? Info)> rows = new();
            string? last = null;
            foreach (ControlEnumInfo info in enums)
            {
                string space = info.Type.Namespace ?? "(no namespace)";
                if (space != last)
                    rows.Add((space, null));
                last = space;
                rows.Add((null, info));
            }
            float inner = MathF.Max(Gui.AvailableSize.x, 200.0f);
            float total = rows.Sum(r => r.Header is not null ? header : item);
            using var canvas = Gui.Canvas("##cc_control_id_rows", new Vector2(inner, total));
            Painter draw = canvas.Draw;
            float y = 0.0f;
            int stripe = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                (string? space, ControlEnumInfo? info) = rows[i];
                if (space is not null)
                {
                    using (Gui.Font(FontStyle.Default, 11.0f))
                        draw.Text(new Vector2(4.0f, y + header - 15.0f), Style.Color(StyleColor.TextDim), space);
                    y += header;
                    stripe = 0;
                    continue;
                }
                Rect row = Rect.FromXYWH(0.0f, y, inner, item);
                bool current = info!.FullName == driver.EnumName;
                Result hit = Gui.HitArea("##cc_enum_row" + i, row);
                bool hovered = (hit & Result.Hovered) != 0;
                if (current)
                    draw.RectFilled(row, Style.Color(StyleColor.Selection), 3.0f);
                else if (hovered)
                    draw.RectFilled(row, Style.Color(StyleColor.ButtonHover), 3.0f);
                else if (stripe % 2 == 1)
                    draw.RectFilled(row, new Color32(255, 255, 255, 8), 3.0f);
                Vector2 dot = new(14.0f, y + item * 0.5f);
                if (current)
                {
                    draw.RectFilled(Rect.FromXYWH(dot.x - 5.0f, dot.y - 5.0f, 10.0f, 10.0f), Style.Color(StyleColor.Accent), 5.0f);
                    draw.RectFilled(Rect.FromXYWH(dot.x - 2.0f, dot.y - 2.0f, 4.0f, 4.0f), Style.Color(StyleColor.TextOnAccent), 2.0f);
                }
                else
                    draw.Rect(Rect.FromXYWH(dot.x - 5.0f, dot.y - 5.0f, 10.0f, 10.0f), Style.Color(StyleColor.TextDim), 5.0f);
                draw.Text(new Vector2(28.0f, y + 3.0f), current ? Style.Color(StyleColor.TextSelected) : Style.Color(StyleColor.Text), info.Name);
                using (Gui.Font(FontStyle.Default, 11.0f))
                    draw.Text(new Vector2(28.0f, y + 18.0f), Style.Color(StyleColor.TextDim), Fit(info.FullName, inner - 34.0f));
                if (hovered)
                    Gui.Tooltip(current ? $"{info.FullName}\nThe profile uses this enum" : $"{info.FullName}\nEntries whose names match are kept; the rest become orphans");
                if ((hit & Result.Clicked) != 0)
                {
                    if (!current)
                        driver.ChangeEnum(info);
                    Gui.ClosePopup();
                }
                y += item;
                stripe++;
            }
        }

        private static string NamespaceOf(string fullName)
        {
            int dot = fullName.LastIndexOf('.');
            return dot > 0 ? fullName[..dot] : string.Empty;
        }

        private static string Fit(string text, float width)
        {
            if (width <= 0.0f || Gui.MeasureText(text).x <= width)
                return text;
            while (text.Length > 1 && Gui.MeasureText(text + "...").x > width)
                text = text[..^1];
            return text + "...";
        }

        private void DrawSchemeSegment()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            using var canvas = Gui.Canvas("##cc_scheme", new Vector2(width, RowHeight + 6.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            string[] labels = { "All", "Keyboard and Mouse", "Gamepad" };
            Icon[] icons = { Icon.Cards, Icon.Keyboard, Icon.Game };
            float cell = (width - 2.0f) / labels.Length;
            for (int i = 0; i < labels.Length; i++)
                if (ToggleButton.Draw(draw, "##scheme" + i, Rect.FromXYWH(1.0f + i * cell, 1.0f, cell - 2.0f, RowHeight), icons[i], null, labels[i], null,
                        i == 0 ? "Show every binding" : $"Show the bindings for {labels[i]}", _scheme == i, true, ToggleDot.None).Clicked())
                    _scheme = i;
        }

        private bool SchemeShown(ControlBinding binding)
        {
            if (_scheme == 0)
                return true;
            ControlScheme scheme = EffectiveScheme(binding);
            return scheme == ControlScheme.Any || scheme == (_scheme == 1 ? ControlScheme.KeyboardMouse : ControlScheme.Gamepad);
        }

        private static ControlScheme EffectiveScheme(ControlBinding binding)
        {
            if (binding.Scheme != ControlScheme.Any)
                return binding.Scheme;
            string first = binding.IsComposite ? binding.Parts.FirstOrDefault(p => p.Length > 0) ?? string.Empty : binding.Path;
            return ControlBinding.SchemeOf(first);
        }

        // ------------------------------------------------------------
        // Live value
        // ------------------------------------------------------------
        private void DrawLive(ControlProfileDriver? driver)
        {
            if (driver is null || driver.Error is not null || _control is null)
                return;
            Gui.Space(EditorStyle.BarGap);
            using var card = Gui.Card("##cc_live", "Live Value", Icon.Stats, null, Style.Color(StyleColor.Icon));
            ControlEntry? entry = driver.Entry(_control);
            if (!ReferenceEquals(_liveFor.Driver, driver) || _liveFor.Control != _control || _liveFor.Version != driver.DraftVersion)
            {
                _liveFor = (driver, _control, driver.DraftVersion);
                _live = new ControlEntryRuntime(entry);
            }
            if (_live is not null && _listen is null)
                _liveValue = _live.Evaluate(Input.State, (float)_clock.Elapsed.TotalSeconds);
            bool twoD = entry?.Bindings.Any(b => b.Type is ControlBindingType.Axis2D or ControlBindingType.Composite2D) == true;
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            float height = twoD ? 64.0f : 30.0f;
            using var canvas = Gui.Canvas("##cc_live_meter", new Vector2(width, height));
            Painter draw = canvas.Draw;
            float barLeft = twoD ? 72.0f : 0.0f;
            if (twoD)
            {
                Rect box = Rect.FromXYWH(0.0f, 0.0f, 64.0f, 64.0f);
                draw.RectFilled(box, Style.Color(StyleColor.SegmentBg), 3.0f);
                draw.Line(new Vector2(32.0f, 4.0f), new Vector2(32.0f, 60.0f), Style.Color(StyleColor.Border));
                draw.Line(new Vector2(4.0f, 32.0f), new Vector2(60.0f, 32.0f), Style.Color(StyleColor.Border));
                draw.Circle(new Vector2(32.0f, 32.0f), 28.0f, Style.Color(StyleColor.Border));
                Vector2 axis = _liveValue.Axis;
                draw.CircleFilled(new Vector2(32.0f + Math.Clamp(axis.x, -1.0f, 1.0f) * 28.0f, 32.0f - Math.Clamp(axis.y, -1.0f, 1.0f) * 28.0f), 4.0f,
                    Style.Color(StyleColor.Accent));
            }
            float barWidth = MathF.Max(width - barLeft, 40.0f);
            Rect bar = Rect.FromXYWH(barLeft, 2.0f, barWidth, 8.0f);
            draw.RectFilled(bar, Style.Color(StyleColor.SegmentBg), 3.0f);
            float magnitude = Math.Clamp(_liveValue.Magnitude, 0.0f, 1.0f);
            if (magnitude > 0.0f)
                draw.RectFilled(Rect.FromXYWH(barLeft, 2.0f, barWidth * magnitude, 8.0f), _liveValue.Pressed ? Style.Color(StyleColor.Accent) : Style.Color(StyleColor.IconData), 3.0f);
            string winner = _liveValue.Binding >= 0 && entry is not null && _liveValue.Binding < entry.Bindings.Count
                ? entry.Bindings[_liveValue.Binding].DisplayName : "idle";
            string value = twoD ? $"({_liveValue.Axis.x:0.00}, {_liveValue.Axis.y:0.00})" : $"{_liveValue.Axis.x:0.00}";
            draw.Text(new Vector2(barLeft, 14.0f), Style.Color(StyleColor.Text), $"{value}  {(_liveValue.Pressed ? "pressed" : "released")}");
            if (twoD)
                draw.Text(new Vector2(barLeft, 32.0f), Style.Color(StyleColor.TextDim), "from " + winner);
            else
                Gui.Tooltip("from " + winner);
        }

        // ------------------------------------------------------------
        // Properties
        // ------------------------------------------------------------
        private void DrawTabs(TabEdge edge, float height)
        {
            List<SideTab> tabs = new(_tabNames.Length);
            for (int i = 0; i < _tabNames.Length; i++)
                tabs.Add(new SideTab(_tabNames[i], _tabIcons[i], null) { DividerBefore = i == 1 });
            int selected = Tab;
            SideTabs.Draw("##cc_tabs", height, edge, tabs, ref selected);
            Tab = selected;
        }

        private void DrawProperties(ControlProfileDriver? driver)
        {
            if (driver is null || driver.Error is not null)
                return;
            using AssetPicker.ReferrerScope referrer = AssetPicker.Referrer(driver.Path);
            if (_compact)
                Gui.Space(EditorStyle.BarGap);
            if (_control is null || driver.Entry(_control) is not ControlEntry entry || _binding < 0 || _binding >= entry.Bindings.Count)
            {
                Gui.Label(_control is null ? "Select a control." : "Select a binding.");
                return;
            }
            ControlBinding binding = entry.Bindings[_binding];
            if (!ReferenceEquals(_fieldsFor, binding) || _fieldsVersion != driver.DraftVersion)
            {
                _fieldsFor = binding;
                _fieldsVersion = driver.DraftVersion;
                _processors.Text = binding.Processors;
                _compositeName.Text = binding.Name;
            }
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                (Icon icon, Color32 color) = binding.IsComposite
                    ? (binding.Type == ControlBindingType.Composite2D ? Icon.Move : Icon.Split, new Color32(140, 170, 230, 255))
                    : DeviceIcon(binding.Path);
                using (var kind = Gui.Canvas("##kind", new Vector2(16.0f, 18.0f)))
                    kind.Draw.Icon(icon, new Vector2(8.0f, 9.0f), 14.0f, color);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(binding.IsComposite || binding.Path.Length > 0 ? binding.DisplayName : "(no path)");
                Gui.FlexibleSpace();
                Gui.Label(TypeLabel(binding.Type));
            }
            Gui.Space(EditorStyle.BarGap);
            if (Tab is 0 or 1)
                DrawPath(driver, entry, binding);
            if (Tab is 0 or 2)
                DrawInteraction(driver, binding);
            if (Tab is 0 or 3)
                DrawProcessors(driver, binding);
        }

        private void DrawPath(ControlProfileDriver driver, ControlEntry entry, ControlBinding binding)
        {
            using (Gui.Card("##cc_path", "Path", Icon.Link, null, Style.Color(StyleColor.Icon)))
            {
                if (binding.IsComposite)
                {
                    if (Gui.Field("Name", _compositeName) && _compositeName.Text != binding.Name)
                    {
                        binding.Name = _compositeName.Text.Trim();
                        driver.Changed();
                        _fieldsVersion = driver.DraftVersion;
                    }
                    int kind = binding.Type == ControlBindingType.Composite2D ? 0 : 1;
                    if (Gui.Combo("Type", ref kind, _compositeLabels))
                    {
                        string[] names = kind == 0 ? ControlPath.Composite2DParts : ControlPath.Composite1DParts;
                        string[] parts = new string[names.Length];
                        for (int i = 0; i < parts.Length; i++)
                            parts[i] = i < binding.Parts.Length ? binding.Parts[i] : string.Empty;
                        binding.Parts = parts;
                        binding.Type = kind == 0 ? ControlBindingType.Composite2D : ControlBindingType.Composite1D;
                        _part = Math.Min(_part, parts.Length - 1);
                        driver.Changed();
                    }
                    for (int p = 0; p < binding.Parts.Length; p++)
                        DrawPathRow(driver, binding, p);
                }
                else
                {
                    DrawPathRow(driver, binding, -1);
                    Gui.PropertyLabel("Type", TypeLabel(binding.Type));
                    Gui.Tooltip("Set by the path");
                }
                int scheme = (int)binding.Scheme;
                if (Gui.Combo("Scheme", ref scheme, _schemeLabels))
                {
                    binding.Scheme = (ControlScheme)scheme;
                    driver.Changed();
                }
                Gui.Tooltip("A profile set to one scheme reads only its bindings (and Any)");
                if (driver.IsDefault(_control!, binding))
                    Gui.Label("From the enum's [Bind] defaults.");
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private void DrawPathRow(ControlProfileDriver driver, ControlBinding binding, int part)
        {
            List<string> items = PathItems();
            string current = part >= 0 ? binding.Parts[part] : binding.Path;
            int index = Math.Max(items.IndexOf(current), 0);
            string label = part >= 0 ? PartName(binding, part) : "Path";
            bool listening = _listen is { } l && l.Control == _control && l.Binding == _binding && l.Part == part;
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (Gui.Vertical())
                {
                    if (Gui.Combo(label, ref index, items))
                        SetPath(driver, binding, part, index == 0 ? string.Empty : items[index]);
                }
                using var canvas = Gui.Canvas("##listen" + part, new Vector2(64.0f, RowHeight));
                if (ToggleButton.Draw(canvas.Draw, "##listen_button" + part, Rect.FromXYWH(0.0f, 0.0f, 64.0f, RowHeight), Icon.None, null,
                        listening ? "Cancel" : "Listen", null, listening ? "Stop listening (Esc)" : "Press a key, button or stick to set the path", listening, true,
                        listening ? ToggleDot.Accent : ToggleDot.None).Clicked())
                {
                    if (listening)
                        _listen = null;
                    else
                        StartListen(_control!, _binding, part);
                }
            }
            if (current.Length > 0 && !ControlPath.TryParse(current, out _))
                Gui.Label($"\"{current}\" isn't a control path.");
        }

        private void SetPath(ControlProfileDriver driver, ControlBinding binding, int part, string path)
        {
            if (part >= 0)
            {
                binding.Parts[part] = path;
                if (binding.Scheme == ControlScheme.Any || part == 0)
                    binding.Scheme = ControlBinding.SchemeOf(binding.Parts.FirstOrDefault(p => p.Length > 0) ?? string.Empty);
            }
            else
            {
                binding.Path = path;
                binding.Type = path.Length > 0 ? ControlPath.InferType(path) : ControlBindingType.Button;
                binding.Scheme = ControlBinding.SchemeOf(path);
            }
            driver.Changed();
        }

        private void DrawInteraction(ControlProfileDriver driver, ControlBinding binding)
        {
            using (Gui.Card("##cc_interaction", "Interaction", Icon.Hand, null, Style.Color(StyleColor.Icon)))
            {
                int interaction = (int)binding.Interaction;
                if (Gui.Combo("Interaction", ref interaction, _interactionLabels))
                {
                    binding.Interaction = (ControlInteraction)interaction;
                    driver.Changed();
                }
                Gui.Tooltip(binding.Interaction switch
                {
                    ControlInteraction.Hold => $"Pressed after it's held for {ControlBindingRuntime.HoldTime:0.##} s",
                    ControlInteraction.Tap => $"Pressed when released within {ControlBindingRuntime.TapTime:0.##} s",
                    ControlInteraction.DoubleTap => $"Pressed on a second press within {ControlBindingRuntime.DoubleTapGap:0.##} s",
                    ControlInteraction.Press => "Pressed for the frame it goes down",
                    _ => "Pressed while it's down",
                });
                if (binding.Type != ControlBindingType.Button || binding.IsComposite)
                {
                    float threshold = binding.Threshold > 0.0f ? binding.Threshold : ControlBindingRuntime.DefaultThreshold;
                    if (Gui.Field("Press Threshold", ref threshold, 0.01f))
                    {
                        binding.Threshold = Math.Clamp(threshold, 0.01f, 1.0f);
                        driver.Changed();
                    }
                    Gui.Tooltip("How far an axis must move to count as pressed when read as a button");
                }
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private void DrawProcessors(ControlProfileDriver driver, ControlBinding binding)
        {
            using (Gui.Card("##cc_processors", "Processors", Icon.Effects, null, Style.Color(StyleColor.Icon)))
            {
                if (Gui.Field("Processors", _processors) && _processors.Text != binding.Processors)
                {
                    binding.Processors = _processors.Text.Trim();
                    driver.Changed();
                    _fieldsVersion = driver.DraftVersion;
                }
                Gui.Tooltip("Comma-separated, in order: Deadzone(0.15), Scale(2), Invert, InvertX, InvertY, Normalize, Clamp");
                if (ControlBindingRuntime.ValidateProcessors(binding.Processors) is string error)
                    Gui.Label(error);
                List<string> add = new() { "Add Processor..." };
                add.AddRange(ControlBindingRuntime.ProcessorNames);
                int pick = 0;
                if (Gui.Combo("##add_processor", ref pick, add) && pick > 0)
                {
                    string name = add[pick];
                    string item = name switch { "Deadzone" => "Deadzone(0.15)", "Scale" => "Scale(1)", _ => name };
                    binding.Processors = binding.Processors.Length == 0 ? item : binding.Processors + ", " + item;
                    driver.Changed();
                }
            }
            Gui.Space(EditorStyle.BarGap);
        }

        // ------------------------------------------------------------
        // Listen
        // ------------------------------------------------------------
        public void StartListen(string control, int binding, int part)
        {
            _listen = (control, binding, part);
            _listenFrames = 0;
            Debug.Log($"[Controls] Listening for {control} binding {binding}{(part >= 0 ? $" part {part}" : string.Empty)}");
        }

        private void UpdateListen(ControlProfileDriver driver)
        {
            if (_listen is not { } listen)
                return;
            if (Gui.KeyPressed(Key.Escape, false) || driver.Entry(listen.Control) is not ControlEntry entry || listen.Binding >= entry.Bindings.Count)
            {
                _listen = null;
                return;
            }
            if (++_listenFrames < 3)
                return;
            if (Detect(Input.State) is not string path || path == "Keyboard/Escape")
                return;
            ControlBinding binding = entry.Bindings[listen.Binding];
            if (listen.Part >= 0 && listen.Part >= binding.Parts.Length)
            {
                _listen = null;
                return;
            }
            SetPath(driver, binding, listen.Part, path);
            Debug.Log($"[Controls] Listen set {listen.Control} to {path}");
            _listen = null;
            if (listen.Part >= 0 && listen.Part + 1 < binding.Parts.Length && binding.Parts[listen.Part + 1].Length == 0)
            {
                _part = listen.Part + 1;
                StartListen(listen.Control, listen.Binding, listen.Part + 1);
            }
        }

        // The first control that went down this frame (buttons and keys on their press, axes past 0.6); mouse movement and
        // the wheel never count.
        public static string? Detect(in InputStateData state)
        {
            _listenPaths ??= ControlPath.All()
                .Select(text => ControlPath.TryParse(text, out ControlPath path) ? (text, path) : (text, default))
                .Where(p => p.Item2.IsValid && !(p.Item2.Device == ControlDevice.Mouse && p.Item2.Type != ControlBindingType.Button))
                .ToList();
            foreach ((string text, ControlPath path) in _listenPaths)
            {
                Vector2 now = path.Read(state);
                Vector2 before = path.Read(state, true);
                if (path.Type == ControlBindingType.Button)
                {
                    if (now.x > 0.5f && before.x <= 0.5f)
                        return text;
                }
                else if (now.Length() > 0.6f && before.Length() <= 0.6f)
                    return text;
            }
            return null;
        }

        // ------------------------------------------------------------
        // Save as
        // ------------------------------------------------------------
        public void SaveAs()
        {
            if (Driver is { } driver)
                OpenSaveAs(driver);
        }

        private void OpenSaveAs(ControlProfileDriver driver)
        {
            string folder = driver.Path.Contains('/') ? driver.Path[..driver.Path.LastIndexOf('/')] : AssetIndex.RootFolder;
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = "Save Control Profile As",
                Context = driver.Path,
                Name = driver.Name + " copy",
                Extension = ControlProfileAsset.Extension,
                Folder = folder,
                DrawPreview = (draw, rect) => draw.Icon(Icon.Game, rect.Center, 28.0f, AssetIndex.ControlProfileColor),
                Commit = path =>
                {
                    if (!driver.SaveAs(path))
                        return "The profile couldn't be saved (see the Console)";
                    SavedAs?.Invoke(path);
                    return null;
                },
            });
        }

        // ------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------
        private static List<string> PathItems() => _pathItems ??= new List<string> { "(none)" }.Concat(ControlPath.All()).ToList();

        public static (Icon Icon, Color32 Color) DeviceIcon(string path) => ControlBinding.SchemeOf(path) switch
        {
            ControlScheme.Gamepad => (Icon.Game, GamepadColor),
            ControlScheme.KeyboardMouse when path.StartsWith("Mouse", StringComparison.OrdinalIgnoreCase) => (Icon.Cursor, MouseColor),
            ControlScheme.KeyboardMouse => (Icon.Keyboard, KeyboardColor),
            _ => (Icon.Link, Style.Color(StyleColor.TextDim)),
        };

        public static string TypeLabel(ControlBindingType type) => type switch
        {
            ControlBindingType.Axis1D => "Axis 1D",
            ControlBindingType.Axis2D => "Axis 2D",
            ControlBindingType.Composite2D => "2D Composite",
            ControlBindingType.Composite1D => "1D Composite",
            _ => "Button",
        };

        private static string PartName(ControlBinding binding, int part)
        {
            string[] names = binding.Type == ControlBindingType.Composite2D ? ControlPath.Composite2DParts : ControlPath.Composite1DParts;
            return part < names.Length ? names[part] : $"Part {part + 1}";
        }

        private static float Chip(Painter draw, float x, float y, string text, Color32 fill, Color32 color)
        {
            Vector2 m = Gui.MeasureText(text);
            Rect rect = Rect.FromXYWH(x, y, m.x + 10.0f, m.y + 2.0f);
            draw.RectFilled(rect, fill, 3.0f);
            draw.Text(new Vector2(x + 5.0f, y + 1.0f), color, text);
            return rect.Width;
        }
    }
}
