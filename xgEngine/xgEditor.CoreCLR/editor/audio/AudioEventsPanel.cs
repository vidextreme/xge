// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Audio Events editor (Center slot): every audio event of the project in one view. Left: Tools and the Events
    // list (search with @tag/+tag, bookmarks, filter, group, sort, events fold to their variations). Middle: Preview, one
    // frame per variation with its waveform, weight and share of plays, under a bar of all shares. Right: the event's
    // properties and tags. Clips' own events are listed too; their settings are edited in the clip's Inspector.
    [PanelTool("Audio Events", Icon = "Note", Unique = true, Priority = 7, Tooltip = "Edit the project's audio events and their variations")]
    public sealed class AudioEventsPanel : Panel, IPanelTool, IPersistentPanel, ITagSource
    {
        private const float RowHeight = 20.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;
        private const float SplitterWidth = 6.0f;
        private const float WaveHeight = 72.0f;
        public const string HistoryKey = "audioevent";
        private const float ToolRow = 22.0f;
        private static readonly Color32 EventColor = new(169, 139, 224, 255);
        private static readonly string[] _filters = { "All", "Clips", "With Variations", "Unsaved", "Excluded From Build", "No Variations" };
        private static readonly string[] _optionNames = { "", "Filter", "Group By", "Sort By" };
        private static readonly string[] _rightTabs = { "All", "Event", "Tags" };
        private static readonly string[] _groups = { "None", "Tag", "Kind" };
        private static readonly string[] _sorts = { "Name", "Variations" };
        private static readonly AudioEvent _previewEvent = AudioEvent.FromText("a0d10e7e00000000a0d10e7e00000001");

        private readonly AudioEventsDriver _driver = AudioEventsDriver.Shared;
        private readonly TagField _search = new("##audio_events_search", TagFieldMode.Search);
        private readonly TagField _tags = new("##audio_event_tags", TagFieldMode.Asset);
        private readonly TextBuffer _idText = new(128);
        private readonly TextBuffer _middlewareText = new(128);
        private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
        private readonly HashSet<string> _closedGroups = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AudioWave> _waves = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Row> _rows = new();
        private ListState _list;
        private string? _selected;
        private int _selectedVariation = -1;
        private string? _shownId;
        private bool _bookmarksOnly;
        private bool _bookmarksGroup = true;
        private int _filter;
        private int _group;
        private int _sort;
        private int _matching;
        private int _options;
        private int _rightTab;
        private AudioPlay _play;
        private int _lastPick = -1;
        private long _playStarted;
        private double _lastPitch = 1.0;
        private readonly AssetPicker _clipPicker = new() { AllowNone = false };
        private Vector2 _pickerAt;
        private string _lastPickText = string.Empty;
        private bool _openAdd;
        private int _hookFrame;

        private enum RowKind { Group, Event, Variation }

        private readonly record struct Row(RowKind Kind, int Depth, string Key, string Label, AudioEventEntry? Event, int Variation, int Count, bool Bookmarked);

        public override string Title => "Audio Events";
        public override string? MenuPath => "General/Audio Events";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Note;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public float LeftWidth { get; set; } = 300.0f;
        public float RightWidth { get; set; } = 300.0f;
        public string? Selected => _selected;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public static AudioEventsPanel Open(string? guid = null, int variation = -1)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<AudioEventsPanel>().Any(p => p.IsOpen);
            AudioEventsPanel panel = Open<AudioEventsPanel>();
            if (!wasOpen)
                panel.Dock();
            if (guid is not null)
                panel.Select(guid, variation);
            panel.Focus();
            return panel;
        }

        public void Select(string guid, int variation = -1)
        {
            _selected = guid;
            _selectedVariation = variation;
            if (variation >= 0)
                _expanded.Add(guid);
        }

        public JsonObject? SaveState() => new()
        {
            ["selected"] = _selected ?? string.Empty,
            ["leftWidth"] = LeftWidth,
            ["rightWidth"] = RightWidth,
            ["group"] = _group,
            ["sort"] = _sort,
            ["bookmarksOnly"] = _bookmarksOnly,
            ["bookmarksGroup"] = _bookmarksGroup,
        };

        public void LoadState(JsonObject state)
        {
            LeftWidth = LayoutState.Number(state, "leftWidth", LeftWidth);
            RightWidth = LayoutState.Number(state, "rightWidth", RightWidth);
            _group = Math.Clamp(LayoutState.Integer(state, "group", 0), 0, _groups.Length - 1);
            _sort = Math.Clamp(LayoutState.Integer(state, "sort", 0), 0, _sorts.Length - 1);
            _bookmarksOnly = state["bookmarksOnly"] is JsonValue b && b.TryGetValue(out bool on) && on;
            _bookmarksGroup = state["bookmarksGroup"] is not JsonValue g || !g.TryGetValue(out bool grouped) || grouped;
            string selected = LayoutState.Text(state, "selected");
            _selected = selected.Length > 0 ? selected : null;
        }

        protected override void OnGUI()
        {
            _driver.Sync();
            RunHook();
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            AudioEventEntry? current = _selected is null ? null : AudioEventLibrary.Find(_selected);
            AudioEventFile? draft = current?.File is not null ? _driver.Draft(current.Guid) : null;
            using (var top = Gui.ScrollArea("##ae_header", new Vector2(0.0f, 34.0f), ScrollAreaFlags.Padded))
                if (top.IsOpen)
                {
                    Fill();
                    DrawHeader(current);
                }
            float bodyHeight = MathF.Max(Gui.AvailableSize.y, 120.0f);
            float total = Gui.AvailableSize.x;
            float left = Math.Clamp(LeftWidth, 200.0f, MathF.Max(total * 0.45f, 200.0f));
            using (Gui.Horizontal(0.0f))
            {
                using (var area = Gui.ScrollArea("##ae_left", new Vector2(left, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawTools(current, draft);
                        Gui.Space(2.0f);
                        DrawEvents(bodyHeight);
                    }
                if (Gui.SplitterVertical("##ae_split_left", ref left, 200.0f, MathF.Max(total * 0.45f, 200.0f)))
                    LeftWidth = left;
                float rest = total - left - SplitterWidth;
                float center = MathF.Max(rest - RightWidth - SplitterWidth, 240.0f);
                using (var area = Gui.ScrollArea("##ae_center", new Vector2(center, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawPreview(current, draft);
                    }
                Rect centerRect = Gui.ItemRect;
                _pickerAt = new Vector2(centerRect.min.x + 8.0f, centerRect.min.y + 34.0f);
                if (Gui.SplitterVertical("##ae_split_right", ref center, 240.0f, MathF.Max(rest - SplitterWidth - 220.0f, 240.0f)))
                    RightWidth = MathF.Max(rest - center - SplitterWidth, 220.0f);
                List<SideTab> tabs = new(_rightTabs.Length);
                tabs.Add(new SideTab(_rightTabs[0], Icon.Cards));
                tabs.Add(new SideTab(_rightTabs[1], Icon.Note, EventColor) { DividerBefore = true });
                tabs.Add(new SideTab(_rightTabs[2], Icon.Tag));
                SideTabs.Draw("##ae_side", bodyHeight, TabEdge.Left, tabs, ref _rightTab);
                using (var area = Gui.ScrollArea("##ae_right", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawProperties(current, draft);
                    }
            }
            DrawAddModal(current, draft);
        }

        private static void Fill()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.ToolbarBg));
        }

        // ------------------------------------------------------------
        // Header and tools
        // ------------------------------------------------------------
        private void DrawHeader(AudioEventEntry? current)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##icon", new Vector2(18.0f, 18.0f)))
                    KindGlyph(icon.Draw, new Vector2(9.0f, 9.0f), 15.0f, current?.File is not null || current is null);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(current?.Id ?? "Audio Events");
                if (current is not null && DrawStar("##hdr_star", current.Guid))
                    PickerHistory.ToggleFavorite(HistoryKey, current.Guid);
                if (_driver.HasPendingChanges)
                {
                    using (var dot = Gui.Canvas("##dirty", new Vector2(12.0f, 18.0f)))
                        dot.Draw.CircleFilled(new Vector2(6.0f, 9.0f), 4.0f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip("Unsaved changes: " + string.Join(", ", _driver.DirtyGuids.Select(g => _driver.Draft(g)?.Id)));
                }
                if (current is not null)
                {
                    bool dirty = _driver.IsDirty(current.Guid);
                    string chip = dirty ? "Unsaved" : "Built";
                    float w = Gui.MeasureText(chip).x + 14.0f;
                    using (var c = Gui.Canvas("##built", new Vector2(w, 18.0f)))
                    {
                        c.Draw.RectFilled(Rect.FromXYWH(0.0f, 1.0f, w, 16.0f), dirty ? new Color32(110, 84, 30, 255) : new Color32(46, 92, 58, 255), 8.0f);
                        c.Draw.Text(new Vector2(7.0f, 9.0f - Gui.MeasureText(chip).y * 0.5f), dirty ? new Color32(240, 200, 120, 255) : new Color32(170, 228, 180, 255), chip);
                    }
                    Gui.Tooltip(dirty ? "Save writes it and rebuilds the event table" : "In the built event table");
                }
                string path = current is null ? string.Empty : current.File is not null ? RelativeToProject(current.Path) : current.Path;
                using (Gui.Font(FontStyle.Mono))
                    Gui.Label(path);
                Gui.FlexibleSpace();
                if (AudioEventLibrary.Broken.Count > 0)
                {
                    using (var warn = Gui.Canvas("##broken", new Vector2(16.0f, 18.0f)))
                        warn.Draw.Icon(Icon.Warning, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip(string.Join("\n", AudioEventLibrary.Broken.Select(b => $"{Path.GetFileName(b.Path)}: {b.Error}")));
                }
            }
        }

        private static void KindGlyph(Painter draw, Vector2 center, float size, bool variations) =>
            draw.Icon(variations ? Icon.Note : Icon.Wave, center, size, variations ? EventColor : AssetIndex.AudioColor);

        private static string RelativeToProject(string full) =>
            ProjectService.Current is { } project ? Path.GetRelativePath(project.Root, full).Replace('\\', '/') : full;

        private void DrawTools(AudioEventEntry? current, AudioEventFile? draft)
        {
            using var card = Gui.Card("##ae_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon));
            bool dirty = _driver.HasPendingChanges;
            bool variation = draft is not null && _selectedVariation >= 0 && _selectedVariation < draft.Variations.Count;
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            float half = width * 0.5f;
            float step = ToolRow + 2.0f;
            using var canvas = Gui.Canvas("##ae_tool_buttons", new Vector2(width, step * 4.0f));
            Painter draw = canvas.Draw;
            float y = 0.0f;
            bool save = ToggleButton.Draw(draw, "##save", Rect.FromXYWH(1.0f, y, half - 2.0f, ToolRow), Icon.Save, null, "Save", null,
                dirty ? "Write every changed event to its .xcu" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked();
            bool revert = ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, ToolRow), Icon.Undo, null, "Revert", null,
                "Drop the unsaved changes", false, dirty, ToggleDot.None).Clicked();
            y += step;
            bool create = ToggleButton.Draw(draw, "##create", Rect.FromXYWH(1.0f, y, width - 2.0f, ToolRow), Icon.Plus, null, "Create Event", null,
                "A new event with variations; asks for its Event ID", false, true, ToggleDot.None).Clicked();
            y += step;
            bool clip = current?.Kind == AudioEventKind.Clip;
            bool add = ToggleButton.Draw(draw, "##add", Rect.FromXYWH(1.0f, y, width - 2.0f, ToolRow), clip ? Icon.Inspector : Icon.Wave, clip ? null : AssetIndex.AudioColor,
                clip ? "Edit Clip in Inspector" : "Add Variations", null, clip ? "A clip's own event is edited in its Inspector" : "Add clips to the selected event",
                false, clip || draft is not null, ToggleDot.None).Clicked();
            y += step;
            bool remove = ToggleButton.Draw(draw, "##remove", Rect.FromXYWH(1.0f, y, width - 2.0f, ToolRow), Icon.Trash, null,
                variation ? "Remove Variation" : "Remove Event", null, variation ? "Take the selected clip out of this event" : "Delete this event's file; its clips stay",
                false, draft is not null, ToggleDot.None).Clicked();
            if (save)
                SaveAll();
            else if (revert)
                _driver.Revert();
            else if (create)
                PromptCreate();
            else if (add && clip && current is not null)
                Selection.Set(new AssetRef(current.Path));
            else if (add)
                OpenAdd();
            else if (remove && current is not null)
            {
                if (variation)
                {
                    _driver.RemoveVariation(current.Guid, _selectedVariation);
                    _selectedVariation = -1;
                }
                else
                    ConfirmRemove(current);
            }
        }

        private void SaveAll()
        {
            foreach (string error in _driver.Save())
                Debug.LogWarning($"[AudioEvents] Not saved: {error}");
        }

        private void PromptCreate()
        {
            CreateDialog.Open(new CreateRequest
            {
                Title = "Create Audio Event",
                Context = "An event with variations, saved in ProjectSettings/AudioEvents",
                Name = CreateDialog.FreeName("New Event", id => AudioEventLibrary.FindId(id) is not null),
                Validate = AudioEventsDriver.ValidateNewId,
                Commit = id =>
                {
                    string? guid = _driver.Create(id, out string? error);
                    if (guid is not null)
                        Select(guid);
                    return error;
                },
            });
        }

        private void ConfirmRemove(AudioEventEntry entry)
        {
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Audio Event",
                Message = $"Remove {entry.Id}?",
                Detail = "Its clips stay in the project. Anything that plays this event will be silent.",
                YesLabel = "Remove Event",
                NoLabel = "Cancel",
                Confirm = () =>
                {
                    if (_driver.Delete(entry.Guid) is { } error)
                        Debug.LogWarning($"[AudioEvents] Could not remove {entry.Id}: {error}");
                    _selected = null;
                },
            });
        }

        private static bool DrawStar(string id, string guid)
        {
            bool on = PickerHistory.IsFavorite(HistoryKey, guid);
            using var star = Gui.Canvas(id, new Vector2(16.0f, 18.0f));
            star.Draw.Icon(Icon.Star, new Vector2(8.0f, 9.0f), 13.0f, on ? Style.Color(StyleColor.IconWarning) : Style.Color(StyleColor.TextDim));
            Gui.Tooltip(on ? "Bookmarked (click to remove)" : "Bookmark this event");
            return (star.Interaction & Result.Clicked) != 0;
        }

        // ------------------------------------------------------------
        // Events list
        // ------------------------------------------------------------
        private void DrawEvents(float bodyHeight)
        {
            using var card = Gui.Card("##ae_events", "Events", Icon.Note, null, EventColor);
            _search.OnSearchGUI(this, "Search");
            using (Gui.Horizontal())
            {
                using (var bar = Gui.Canvas("##ae_bar", new Vector2(4 * 28.0f, ToolRow)))
                {
                    Painter draw = bar.Draw;
                    if (ToggleButton.Draw(draw, "##bm_only", Rect.FromXYWH(0.0f, 0.0f, 26.0f, ToolRow), Icon.Star, null, null, null,
                        "Show only bookmarks", _bookmarksOnly, true, ToggleDot.None).Clicked())
                        _bookmarksOnly = !_bookmarksOnly;
                    OptionButton(draw, 1, Icon.Filter, _filter != 0);
                    OptionButton(draw, 2, Icon.Stack, _group != 0 || !_bookmarksGroup);
                    OptionButton(draw, 3, Icon.Sort, _sort != 0);
                }
                Gui.FlexibleSpace();
                if (Gui.Button("Expand All"))
                    foreach (AudioEventEntry e in AudioEventLibrary.Entries)
                        _expanded.Add(e.Guid);
                if (Gui.Button("Collapse"))
                {
                    _expanded.Clear();
                    _closedGroups.Clear();
                }
            }
            float optionsHeight = DrawOptions();
            BuildRows();
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            float height = MathF.Max(bodyHeight - 250.0f - optionsHeight, 6 * RowHeight);
            using (ListScope list = Gui.List("##ae_rows", ref _list, new Vector2(0.0f, height)))
            {
                if (list.IsOpen)
                    for (int i = _list.First; i < _list.Last && i < _rows.Count; ++i)
                        DrawRow(i, _rows[i]);
            }
            using (var foot = Gui.Canvas("##ae_count", new Vector2(MathF.Max(Gui.AvailableSize.x, 60.0f), 18.0f)))
                foot.Draw.Text(new Vector2(2.0f, 2.0f), Style.Color(StyleColor.TextDim), $"{_matching} of {AudioEventLibrary.Entries.Count} events");
        }

        private void OptionButton(Painter draw, int option, Icon icon, bool active)
        {
            bool on = _options == option;
            if (ToggleButton.Draw(draw, "##opt" + option, Rect.FromXYWH(option * 28.0f, 0.0f, 26.0f, ToolRow), icon, null, null, null,
                _optionNames[option] + (active ? " (changed)" : string.Empty), on, true, active ? ToggleDot.Accent : ToggleDot.None).Clicked())
                _options = on ? 0 : option;
        }

        private float DrawOptions()
        {
            if (_options == 0)
                return 0.0f;
            string[] items = _options == 1 ? _filters : _options == 2 ? _groups : _sorts;
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            int columns = _options == 1 ? 2 : items.Length;
            int lines = (items.Length + columns - 1) / columns;
            float cell = width / columns;
            float height = 18.0f + (lines + (_options == 2 ? 1 : 0)) * (ToolRow + 2.0f);
            using var canvas = Gui.Canvas("##ae_options", new Vector2(width, height));
            Painter draw = canvas.Draw;
            draw.Text(new Vector2(2.0f, 1.0f), Style.Color(StyleColor.TextDim), _optionNames[_options]);
            int current = _options == 1 ? _filter : _options == 2 ? _group : _sort;
            for (int i = 0; i < items.Length; i++)
            {
                Rect rect = Rect.FromXYWH(1.0f + (i % columns) * cell, 18.0f + (i / columns) * (ToolRow + 2.0f), cell - 2.0f, ToolRow);
                string? badge = _options == 1 ? AudioEventLibrary.Entries.Count(e => FilterOk(e, i)).ToString() : null;
                if (!ToggleButton.Draw(draw, "##optv" + i, rect, Icon.None, null, items[i], badge, null, i == current, true, ToggleDot.Radio).Clicked())
                    continue;
                if (_options == 1)
                    _filter = i;
                else if (_options == 2)
                    _group = i;
                else
                    _sort = i;
            }
            if (_options == 2 && ToggleButton.Draw(draw, "##bm_group", Rect.FromXYWH(1.0f, 18.0f + lines * (ToolRow + 2.0f), width - 2.0f, ToolRow), Icon.Star, null,
                "Show Bookmarks Group", null, "List bookmarked events in their own group at the top", _bookmarksGroup, true, ToggleDot.Check).Clicked())
                _bookmarksGroup = !_bookmarksGroup;
            return height;
        }

        private void DrawRow(int index, Row row)
        {
            bool selected = row.Kind == RowKind.Event ? row.Event?.Guid == _selected && _selectedVariation < 0
                : row.Kind == RowKind.Variation && row.Event?.Guid == _selected && row.Variation == _selectedVariation;
            bool expanded = row.Kind == RowKind.Group ? !_closedGroups.Contains(row.Key) : row.Event is not null && _expanded.Contains(row.Event.Guid);
            TreeRowFlags flags = (row.Count > 0 && row.Kind != RowKind.Variation ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                | (expanded ? TreeRowFlags.Expanded : TreeRowFlags.None) | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);
            using TreeRowScope scope = Gui.TreeRow(index, row.Depth, flags);
            float width = Gui.AvailableSize.x - TreeArrowOffset - row.Depth * TreeIndent;
            bool onStar = row.Kind == RowKind.Event && Gui.MousePosition.x >= width - 20.0f;
            if (scope.Toggled)
            {
                if (row.Kind == RowKind.Group)
                {
                    if (!_closedGroups.Remove(row.Key))
                        _closedGroups.Add(row.Key);
                }
                else if (row.Event is { } e && !_expanded.Remove(e.Guid))
                    _expanded.Add(e.Guid);
            }
            else if (scope.Clicked && onStar && row.Event is { } starred)
                PickerHistory.ToggleFavorite(HistoryKey, starred.Guid);
            else if (scope.Clicked && row.Kind == RowKind.Group)
            {
                if (!_closedGroups.Remove(row.Key))
                    _closedGroups.Add(row.Key);
            }
            else if (scope.Clicked && row.Event is { } clicked)
            {
                _selected = clicked.Guid;
                _selectedVariation = row.Kind == RowKind.Variation ? row.Variation : -1;
            }
            Painter draw = scope.Draw;
            float left = -(TreeArrowOffset + row.Depth * TreeIndent);
            if (selected)
                EditorStyle.SelectionBar(draw, left, RowHeight);
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            Color32 dim = Style.Color(StyleColor.TextDim);
            if (row.Kind == RowKind.Group)
            {
                float x = 2.0f;
                if (row.Key == "Bookmarks")
                {
                    draw.Icon(Icon.Star, new Vector2(8.0f, RowHeight * 0.5f), 12.0f, Style.Color(StyleColor.IconWarning));
                    x = 18.0f;
                }
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(x, textY), Style.Color(StyleColor.Text), row.Label);
                string groupCount = row.Count.ToString();
                draw.Text(new Vector2(width - Gui.MeasureText(groupCount).x - 6.0f, textY), dim, groupCount);
                return;
            }
            AudioEventEntry entry = row.Event!;
            bool variationRow = row.Kind == RowKind.Variation;
            AudioEventFile? file = entry.File is not null ? _driver.Draft(entry.Guid) : null;
            if (variationRow)
                draw.Icon(Icon.Wave, new Vector2(8.0f, RowHeight * 0.5f), 12.0f, AssetIndex.AudioColor);
            else
                KindGlyph(draw, new Vector2(8.0f, RowHeight * 0.5f), 12.0f, file is not null);
            Color32 text = Style.Color(variationRow && Searching && !VariationMatches(file, row.Variation) ? StyleColor.TextDim : StyleColor.Text);
            draw.Text(new Vector2(20.0f, textY), text, row.Label);
            float after = 20.0f + Gui.MeasureText(row.Label).x + 6.0f;
            if (!variationRow && _driver.IsDirty(entry.Guid))
                draw.CircleFilled(new Vector2(after + 3.0f, RowHeight * 0.5f), 3.5f, Style.Color(StyleColor.IconWarning));
            float right = width - (variationRow ? 6.0f : 24.0f);
            string count = variationRow && file is not null && row.Variation < file.Variations.Count ? $"{file.Variations[row.Variation].Weight:0.0}"
                : file is not null ? $"{file.Variations.Count}" : string.Empty;
            if (count.Length > 0)
            {
                right -= Gui.MeasureText(count).x;
                draw.Text(new Vector2(right, textY), !variationRow && file?.Variations.Count == 0 ? Style.Color(StyleColor.IconWarning) : dim, count);
                right -= 8.0f;
            }
            bool excluded = file?.ExcludeFromBuild == true || entry.Clip?.ExcludeFromBuild == true;
            if (!variationRow && (excluded || entry.IsClash))
            {
                string note = entry.IsClash ? "clash" : "excluded";
                right -= Gui.MeasureText(note).x;
                draw.Text(new Vector2(right, textY), entry.IsClash ? Style.Color(StyleColor.IconWarning) : dim, note);
            }
            bool hovered = scope.Interaction.Hovered();
            if (!variationRow)
                draw.Icon(Icon.Star, new Vector2(width - 11.0f, RowHeight * 0.5f), 11.0f, row.Bookmarked ? Style.Color(StyleColor.IconWarning)
                    : hovered && onStar ? Style.Color(StyleColor.Text) : new Color32(dim.r, dim.g, dim.b, 110));
            if (hovered)
                Gui.Tooltip(onStar ? (row.Bookmarked ? "Remove the bookmark" : "Bookmark this event")
                    : variationRow ? ClipPathOf(file, row.Variation) ?? "Missing clip"
                    : entry.IsClash ? $"Asks for '{entry.DeclaredId}', which another event has; plays as '{entry.Id}'"
                    : file is not null ? RelativeToProject(entry.Path) : entry.Path);
        }

        private bool Searching => !_search.Query.IsEmpty || _search.SearchText.Length > 0;

        private static string? ClipPathOf(AudioEventFile? file, int variation) =>
            file is not null && variation < file.Variations.Count ? AudioEventLibrary.ClipPath(file.Variations[variation].Clip) : null;

        private bool VariationMatches(AudioEventFile? file, int variation)
        {
            if (file is null || variation >= file.Variations.Count)
                return false;
            AudioVariationEntry v = file.Variations[variation];
            string text = _search.SearchText;
            bool textOk = text.Length == 0 || v.Name.Contains(text, StringComparison.OrdinalIgnoreCase);
            string? path = AudioEventLibrary.ClipPath(v.Clip);
            bool tagsOk = _search.Query.IsEmpty || (path is not null && _search.Query.Matches(t => HasTag(path, t)));
            return textOk && tagsOk;
        }

        private static bool HasTag(string clipPath, string tag) =>
            ProjectService.Assets is { } assets && (assets.TagsOf(clipPath).Contains(tag) || assets.ImportTagsOf(clipPath).Contains(tag));

        private bool EventHasTag(AudioEventEntry e, AudioEventFile? file, string tag)
        {
            if ((file?.Tags ?? (IReadOnlyList<string>)e.Tags).Contains(tag))
                return true;
            return tag switch
            {
                "@kind:clip" => e.Kind == AudioEventKind.Clip,
                "@kind:variations" => e.Kind == AudioEventKind.Variations,
                "@state:unsaved" => _driver.IsDirty(e.Guid),
                "@state:excluded" => file?.ExcludeFromBuild == true || e.Clip?.ExcludeFromBuild == true,
                "@state:clash" => e.IsClash,
                _ when tag.StartsWith("@bus:", StringComparison.Ordinal) => string.Equals(AudioMixerDriver.BusOf(e), tag[5..], StringComparison.OrdinalIgnoreCase),
                _ => e.Kind == AudioEventKind.Clip && HasTag(e.Path, tag),
            };
        }

        private (bool Show, bool ByVariation) Matches(AudioEventEntry e)
        {
            AudioEventFile? file = e.File is not null ? _driver.Draft(e.Guid) : null;
            if (!FilterOk(e, _filter) || (_bookmarksOnly && !PickerHistory.IsFavorite(HistoryKey, e.Guid)))
                return (false, false);
            if (!Searching)
                return (true, false);
            string text = _search.SearchText;
            bool own = (text.Length == 0 || e.Id.Contains(text, StringComparison.OrdinalIgnoreCase))
                && (_search.Query.IsEmpty || _search.Query.Matches(t => EventHasTag(e, file, t)));
            if (own)
                return (true, false);
            bool byVariation = file is not null && Enumerable.Range(0, file.Variations.Count).Any(i => VariationMatches(file, i));
            return (byVariation, byVariation);
        }

        private bool FilterOk(AudioEventEntry e, int filter)
        {
            AudioEventFile? file = e.File is not null ? _driver.Draft(e.Guid) : null;
            return filter switch
            {
                1 => e.Kind == AudioEventKind.Clip,
                2 => e.Kind == AudioEventKind.Variations,
                3 => _driver.IsDirty(e.Guid),
                4 => file?.ExcludeFromBuild == true || e.Clip?.ExcludeFromBuild == true,
                5 => e.Kind == AudioEventKind.Variations && file?.Variations.Count == 0,
                _ => true,
            };
        }

        private void BuildRows()
        {
            _rows.Clear();
            List<(AudioEventEntry Entry, bool ByVariation)> shown = new();
            foreach (AudioEventEntry e in AudioEventLibrary.Entries)
            {
                (bool show, bool byVariation) = Matches(e);
                if (show)
                    shown.Add((e, byVariation));
            }
            _matching = shown.Count;
            List<(AudioEventEntry Entry, bool ByVariation)> list = (_sort == 1
                ? shown.OrderByDescending(s => s.Entry.File?.Variations.Count ?? 0).ThenBy(s => s.Entry.Id, StringComparer.OrdinalIgnoreCase)
                : shown.OrderBy(s => s.Entry.Id, StringComparer.OrdinalIgnoreCase)).ToList();
            List<(AudioEventEntry Entry, bool ByVariation)> bookmarks = list.Where(s => PickerHistory.IsFavorite(HistoryKey, s.Entry.Guid)).ToList();
            bool showBookmarks = _bookmarksGroup && bookmarks.Count > 0 && !_bookmarksOnly;
            if (showBookmarks)
                AddGroup("Bookmarks", "Bookmarks", bookmarks);
            if (_group == 0 && showBookmarks)
            {
                AddGroup("All Events", "All Events", list);
                return;
            }
            if (_group == 0)
            {
                foreach ((AudioEventEntry e, bool byVariation) in list)
                    AddEvent(e, 0, byVariation);
                return;
            }
            IEnumerable<IGrouping<string, (AudioEventEntry Entry, bool ByVariation)>> groups = _group == 1
                ? list.SelectMany(s => (s.Entry.Tags.Count > 0 ? s.Entry.Tags : new[] { "(untagged)" }).Select(t => (Tag: t, Item: s)))
                    .GroupBy(x => x.Tag, x => x.Item).OrderBy(g => g.Key, StringComparer.Ordinal)
                : list.GroupBy(s => s.Entry.Kind == AudioEventKind.Clip ? "Clips" : "With Variations").OrderBy(g => g.Key, StringComparer.Ordinal);
            foreach (var g in groups)
                AddGroup("group:" + g.Key, g.Key, g.ToList());
        }

        private void AddGroup(string key, string label, List<(AudioEventEntry Entry, bool ByVariation)> items)
        {
            _rows.Add(new Row(RowKind.Group, 0, key, label, null, -1, items.Count, false));
            if (_closedGroups.Contains(key))
                return;
            foreach ((AudioEventEntry e, bool byVariation) in items)
                AddEvent(e, 1, byVariation);
        }

        private void AddEvent(AudioEventEntry e, int depth, bool byVariation)
        {
            AudioEventFile? file = e.File is not null ? _driver.Draft(e.Guid) : null;
            int count = file?.Variations.Count ?? 0;
            _rows.Add(new Row(RowKind.Event, depth, e.Guid, e.Id, e, -1, count, PickerHistory.IsFavorite(HistoryKey, e.Guid)));
            if (file is null || (!_expanded.Contains(e.Guid) && !byVariation))
                return;
            for (int i = 0; i < file.Variations.Count; i++)
                _rows.Add(new Row(RowKind.Variation, depth + 1, e.Guid + "/" + i, file.Variations[i].Name, e, i, 0, false));
        }

        // ------------------------------------------------------------
        // Preview
        // ------------------------------------------------------------
        private void DrawPreview(AudioEventEntry? current, AudioEventFile? draft)
        {
            using (Gui.Card("##ae_preview", "Preview", Icon.Audio, null, AssetIndex.AudioColor))
            {
                if (current is null)
                {
                    Gui.Label("Select an event, or create one with Create Event.");
                    return;
                }
                bool playing = _play.IsValid && Audio.IsPlaying(_play);
                using (Gui.Horizontal(EditorStyle.BarGap))
                {
                    using (var bar = Gui.Canvas("##ae_play", new Vector2(110.0f, ToolRow)))
                        if (ToggleButton.Draw(bar.Draw, "##play_event", Rect.FromXYWH(0.0f, 0.0f, 108.0f, ToolRow), playing ? Icon.Pause : Icon.Play, null,
                            playing ? "Stop" : "Play Event", null,
                            Audio.IsAvailable ? "Plays the event as it is now, unsaved edits included" : "No audio backend: set \"AudioModule\": \"xgAudioMiniaudio\" in gameconfig.json",
                            true, Audio.IsAvailable, ToggleDot.None).Clicked())
                            TogglePlay(current, draft);
                    Gui.Label(draft is null ? "A single clip" : draft.Variations.Count == 0 ? "No variations yet" : _lastPickText.Length > 0 ? _lastPickText : "Each play picks one clip by its weight");
                    Gui.FlexibleSpace();
                    if (draft is not null)
                        Gui.Label(draft.Bus + " bus");
                }
                if (draft is null)
                {
                    DrawWave(current.Path, -1);
                    return;
                }
                DrawShareBar(draft);
            }
            if (draft is null)
                return;
            float[] shares = draft.Shares();
            for (int i = 0; i < draft.Variations.Count; i++)
            {
                Gui.Space(2.0f);
                if (!DrawVariationFrame(current, draft, i, shares[i]))
                    break;
            }
            Gui.Space(2.0f);
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            using (var add = Gui.Canvas("##ae_add", new Vector2(width, 64.0f)))
            {
                Painter draw = add.Draw;
                Result hit = Gui.HitArea("##ae_add_hit", Rect.FromXYWH(0.0f, 0.0f, width, 64.0f));
                Color32 edge = hit.Hovered() ? Style.Color(StyleColor.Accent) : Style.Color(StyleColor.Border);
                for (float x = 4.0f; x < width - 4.0f; x += 8.0f)
                {
                    draw.Line(new Vector2(x, 0.5f), new Vector2(MathF.Min(x + 4.0f, width), 0.5f), edge);
                    draw.Line(new Vector2(x, 63.5f), new Vector2(MathF.Min(x + 4.0f, width), 63.5f), edge);
                }
                for (float y = 4.0f; y < 60.0f; y += 8.0f)
                {
                    draw.Line(new Vector2(0.5f, y), new Vector2(0.5f, y + 4.0f), edge);
                    draw.Line(new Vector2(width - 0.5f, y), new Vector2(width - 0.5f, y + 4.0f), edge);
                }
                const string label = "Add Variations";
                Vector2 size = Gui.MeasureText(label);
                float cx = (width - size.x) * 0.5f + 8.0f;
                draw.Icon(Icon.Plus, new Vector2(cx - 12.0f, 32.0f), 12.0f, Style.Color(StyleColor.TextDim));
                draw.Text(new Vector2(cx, 32.0f - size.y * 0.5f), Style.Color(StyleColor.TextDim), label);
                Gui.Tooltip("Pick clips to add, or drop clips from the Navigator here");
                if (hit.Clicked())
                    OpenAdd();
            }
            DropClips(current, Gui.ItemRect);
        }

        private void DropClips(AudioEventEntry current, Rect near)
        {
            if (!DragPayload.IsDragging && !DragPayload.IsDropping)
                return;
            List<AssetRef> clips = DragPayload.Assets.Where(a => AudioClipAssets.IsAudioClip(a.Path)).ToList();
            if (clips.Count == 0)
                return;
            Vector2 mouse = Gui.MousePosition;
            Rect area = new(new Vector2(near.min.x - 300.0f, near.min.y - 60.0f), new Vector2(near.max.x + 300.0f, near.max.y + 10.0f));
            if (mouse.x < area.min.x || mouse.x > area.max.x || mouse.y < area.min.y || mouse.y > area.max.y)
                return;
            DragPayload.Hover(this, $"Add {clips.Count} clip(s) to {current.Id}", true);
            if (!DragPayload.IsDropping)
                return;
            DragPayload.Take();
            foreach (AssetRef clip in clips)
                _driver.AddVariation(current.Guid, clip.Path);
            _expanded.Add(current.Guid);
        }

        public AudioPlayInfo? TogglePlay(AudioEventEntry current, AudioEventFile? draft)
        {
            if (_play.IsValid && Audio.IsPlaying(_play))
            {
                Audio.Stop(_play);
                _play = default;
                return null;
            }
            if (draft is not null)
            {
                Audio.DefineEvent(_previewEvent, AudioEventLibrary.Definition(draft, string.Empty));
                _play = Audio.Play(_previewEvent, AudioPlayOptions.EditorPreview);
            }
            else
                _play = Audio.Play(AudioEvent.FromText(current.Guid), AudioPlayOptions.EditorPreview);
            _lastPick = -1;
            _lastPickText = string.Empty;
            _playStarted = Environment.TickCount64;
            if (!Audio.TryGetPlayInfo(_play, out AudioPlayInfo info))
                return null;
            if (draft is not null && info.Variation >= 0 && info.Variation < draft.Variations.Count)
            {
                _lastPick = info.Variation;
                _lastPitch = info.Pitch;
                _lastPickText = $"Picked {draft.Variations[info.Variation].Name}, volume {info.Volume:0.00}, pitch {info.Pitch:0.00}";
            }
            return info;
        }

        private void DrawShareBar(AudioEventFile draft)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            float[] shares = draft.Shares();
            const float height = 18.0f;
            using var bar = Gui.Canvas("##shares", new Vector2(width, height));
            Painter draw = bar.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, height), Style.Color(StyleColor.ViewportBg), 2.0f);
            float x = 0.0f;
            for (int i = 0; i < shares.Length; i++)
            {
                float w = shares[i] * width;
                if (w <= 0.0f)
                    continue;
                bool on = i == _selectedVariation;
                Rect seg = Rect.FromXYWH(x, 0.0f, MathF.Max(w - 1.0f, 1.0f), height);
                Color32 fill = on ? Style.Color(StyleColor.Accent) : i == _lastPick ? new Color32(150, 214, 156, 255)
                    : i % 2 == 0 ? new Color32(64, 120, 72, 255) : new Color32(54, 104, 62, 255);
                draw.RectFilled(seg, fill, 2.0f);
                string label = $"{i + 1:00} · {shares[i] * 100.0f:0}%";
                if (Gui.MeasureText(label).x + 8.0f <= w)
                    draw.Text(new Vector2(x + 5.0f, (height - Gui.MeasureText(label).y) * 0.5f), on ? Style.Color(StyleColor.TextOnAccent) : new Color32(232, 240, 232, 255), label);
                if (Gui.HitArea("##share" + i, seg).Clicked())
                    _selectedVariation = on ? -1 : i;
                Gui.Tooltip($"{draft.Variations[i].Name}: {shares[i] * 100.0f:0}% of the plays");
                x += w;
            }
        }

        private bool DrawVariationFrame(AudioEventEntry current, AudioEventFile draft, int index, float share)
        {
            AudioVariationEntry v = draft.Variations[index];
            string? path = AudioEventLibrary.ClipPath(v.Clip);
            string title = path is null ? $"{v.Name} (missing clip)" : Path.GetFileName(path);
            bool selected = index == _selectedVariation;
            Gui.CardAction(Icon.WinClose, "Remove from this event");
            using var card = Gui.Card("##var" + index, title, Icon.Wave, null, selected ? Style.Color(StyleColor.Accent) : AssetIndex.AudioColor);
            if (Gui.TakeCardAction())
            {
                _driver.RemoveVariation(current.Guid, index);
                if (_selectedVariation >= index)
                    _selectedVariation = -1;
                return false;
            }
            if (!card.IsOpen)
                return true;
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var row = Gui.Canvas("##vrow" + index, new Vector2(56.0f, ToolRow)))
                {
                    bool previewing = path is not null && Wave(path).IsPlaying;
                    if (ToggleButton.Draw(row.Draw, "##vplay" + index, Rect.FromXYWH(0.0f, 0.0f, 26.0f, ToolRow), previewing ? Icon.Pause : Icon.Play, null, null, null,
                        "Play this clip", false, path is not null && Audio.IsAvailable, ToggleDot.None).Clicked() && path is not null)
                        Wave(path).TogglePreview(new AudioEventSettings(v.Name));
                    if (ToggleButton.Draw(row.Draw, "##vsel" + index, Rect.FromXYWH(28.0f, 0.0f, 26.0f, ToolRow), Icon.Cursor, null, null, null,
                        selected ? "Selected: edit it on the right" : "Select this clip", selected, true, ToggleDot.None).Clicked())
                        _selectedVariation = selected ? -1 : index;
                }
                if (path is not null && AudioClipUse(path) == "Both")
                {
                    Gui.Label("Both");
                    Gui.Tooltip("Also played by itself, as its own event");
                }
            }
            if (path is not null)
                DrawWave(path, index);
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                float weight = v.Weight;
                if (Gui.Slider("Weight##" + index, ref weight, 0.0f, 4.0f))
                    _driver.SetWeight(current.Guid, index, weight);
                Gui.Tooltip("Chance to be picked: its weight over the sum of the weights; 0 never plays");
                Gui.Label($"{share * 100.0f:0}%");
                Gui.Tooltip("Its share of the plays");
            }
            if (path is not null && ProjectService.Assets is { } assets && assets.TagsOf(path) is { Count: > 0 } tags)
                using (Gui.Font(FontStyle.Mono))
                    Gui.Label(string.Join("  ", tags));
            return true;
        }

        private static string? AudioClipUse(string clipPath) =>
            ProjectService.Assets?.ImportTagsOf(clipPath) is { } tags ? tags.Contains("@kind:both") ? "Both" : tags.Contains("@kind:variation") ? "Variation" : "Event" : null;

        private AudioWave Wave(string clipPath)
        {
            if (!_waves.TryGetValue(clipPath, out AudioWave? wave))
                _waves[clipPath] = wave = new AudioWave();
            return wave;
        }

        private void DrawWave(string clipPath, int index)
        {
            if (ProjectService.Assets is not { } assets || !AudioClipAssets.IsAudioClip(clipPath))
                return;
            AudioWave wave = Wave(clipPath);
            wave.Request(assets.FullPath(clipPath), new AudioImportSettings());
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            using var canvas = Gui.Canvas("##wave" + index, new Vector2(width, WaveHeight));
            double at = -1.0;
            if (index >= 0 && index == _lastPick && _play.IsValid && Audio.IsPlaying(_play))
                at = (Environment.TickCount64 - _playStarted) / 1000.0 * _lastPitch;
            wave.Draw(canvas.Draw, width, WaveHeight, 1.0, false, at);
            if (index >= 0 && Gui.HitArea("##wavehit" + index, Rect.FromXYWH(0.0f, 0.0f, width, WaveHeight)).Clicked())
                _selectedVariation = _selectedVariation == index ? -1 : index;
        }

        // ------------------------------------------------------------
        // Properties
        // ------------------------------------------------------------
        private void DrawProperties(AudioEventEntry? current, AudioEventFile? draft)
        {
            if (current is null)
                return;
            bool variation = draft is not null && _selectedVariation >= 0 && _selectedVariation < draft.Variations.Count;
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##side_icon", new Vector2(18.0f, 18.0f)))
                    KindGlyph(icon.Draw, new Vector2(9.0f, 9.0f), 15.0f, draft is not null && !variation);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(variation ? draft!.Variations[_selectedVariation].Name : current.Id);
                Gui.FlexibleSpace();
                Gui.Label(variation ? "Variation" : draft is not null ? "Event with variations" : "Single clip event");
            }
            Gui.Space(2.0f);
            if (variation)
            {
                DrawVariationProperties(draft!, _selectedVariation);
                return;
            }
            if (_driver.ChangedOnDisk(current.Guid))
            {
                using (Gui.Card("##ae_disk", "Changed on Disk", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
                    Gui.Label("The file changed outside the editor. Your edits are kept; Revert takes the new version.");
                Gui.Space(2.0f);
            }
            if (draft is null)
            {
                DrawClipEvent(current);
                return;
            }
            if (_rightTab != 2)
            using (Gui.Card("##ae_event", "Event", Icon.Note, null, EventColor))
            {
                if (_shownId != current.Guid)
                {
                    _shownId = current.Guid;
                    _idText.Text = draft.Id;
                    _middlewareText.Text = draft.Middleware;
                }
                if (Gui.Field("Event ID", _idText))
                    draft.Id = _idText.Text.Trim();
                Gui.Tooltip("The name scripts play it by; also its file name. Renaming breaks nothing that was picked");
                Span<float> volume = stackalloc float[2] { draft.VolumeMin, draft.VolumeMax };
                if (Gui.Field("Volume", volume, NumberFieldStyle.Tagged("min max")))
                {
                    draft.VolumeMin = Math.Clamp(volume[0], 0.0f, 4.0f);
                    draft.VolumeMax = Math.Clamp(volume[1], 0.0f, 4.0f);
                }
                Gui.Tooltip("Each play gets a volume in this range");
                Span<float> pitch = stackalloc float[2] { draft.PitchMin, draft.PitchMax };
                if (Gui.Field("Pitch", pitch, NumberFieldStyle.Tagged("min max")))
                {
                    draft.PitchMin = Math.Clamp(pitch[0], 0.05f, 4.0f);
                    draft.PitchMax = Math.Clamp(pitch[1], 0.05f, 4.0f);
                }
                Gui.Tooltip("Each play gets a pitch in this range");
                bool loop = draft.Loop;
                if (Gui.Checkbox("Loop", ref loop))
                    draft.Loop = loop;
                bool spatial = draft.Spatial;
                if (Gui.Checkbox("3D", ref spatial))
                    draft.Spatial = spatial;
                using (Gui.Disabled(!draft.Spatial))
                {
                    Span<float> distance = stackalloc float[2] { draft.MinDistance, draft.MaxDistance };
                    if (Gui.Field("Distance (m)", distance, NumberFieldStyle.Tagged("min max")))
                    {
                        draft.MinDistance = Math.Clamp(distance[0], 0.01f, 10000.0f);
                        draft.MaxDistance = Math.Clamp(distance[1], 0.01f, 100000.0f);
                    }
                }
                int maxPlaying = draft.MaxPlaying;
                if (Gui.Field("Max Playing", ref maxPlaying))
                    draft.MaxPlaying = Math.Clamp(maxPlaying, 0, 256);
                Gui.Tooltip("How many may play at once (the oldest stops); 0 = no limit");
                string[] buses = AudioMixerDriver.Shared.Choices(draft.Bus);
                int bus = Array.IndexOf(buses, draft.Bus);
                if (Gui.Combo("Bus", ref bus, buses))
                    draft.Bus = buses[bus];
                Gui.Tooltip("The mixer bus it plays on; edit buses in the Audio Mixer");
                if (Gui.Field("Middleware Name", _middlewareText))
                    draft.Middleware = _middlewareText.Text.Trim();
                Gui.Tooltip("FMOD or Wwise event name when it differs from the Event ID; only used by those backends");
                bool exclude = draft.ExcludeFromBuild;
                if (Gui.Checkbox("Exclude From Build", ref exclude))
                    draft.ExcludeFromBuild = exclude;
                Gui.Tooltip("Left out of the player's event table");
            }
            if (draft.Problem() is { } problem)
            {
                Gui.Space(2.0f);
                using (Gui.Card("##ae_problem", "Can't Save", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
                    Gui.Label(problem);
            }
            if (_rightTab == 1)
                return;
            Gui.Space(2.0f);
            using (Gui.Card("##ae_tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
            {
                List<string> auto = new() { "@kind:variations", "@bus:" + draft.Bus.ToLowerInvariant() };
                if (draft.ExcludeFromBuild)
                    auto.Add("@state:excluded");
                _tags.OnListGUI(this, draft.Tags, auto, "No tags", tag =>
                {
                    if (!draft.Tags.Contains(tag))
                        draft.Tags.Add(tag);
                }, tag => draft.Tags.Remove(tag));
            }
        }

        private void DrawVariationProperties(AudioEventFile draft, int index)
        {
            AudioVariationEntry v = draft.Variations[index];
            string? path = AudioEventLibrary.ClipPath(v.Clip);
            using (Gui.Card("##ae_var", "Clip", Icon.Wave, null, AssetIndex.AudioColor))
            {
                Gui.PropertyLabel("File", path ?? "Missing clip");
                Gui.PropertyLabel("Use As", path is null ? "-" : AudioClipUse(path) ?? "-");
                Gui.Tooltip("Change it in the clip's Inspector");
                string usedIn = string.Join(", ", AudioEventLibrary.Entries.Where(e => e.File is not null
                    && _driver.Draft(e.Guid)?.Variations.Any(x => x.Clip == v.Clip) == true).Select(e => e.Id));
                Gui.PropertyLabel("Used In", usedIn);
                float weight = v.Weight;
                if (Gui.Slider("Weight", ref weight, 0.0f, 4.0f) && _selected is not null)
                    _driver.SetWeight(_selected, index, weight);
                using (Gui.Disabled(path is null))
                    if (Gui.Button("Open Clip") && path is not null)
                        Selection.Set(new AssetRef(path));
            }
        }

        private static void DrawClipEvent(AudioEventEntry current)
        {
            using (Gui.Card("##ae_clip", "Clip Event", Icon.Audio, null, AssetIndex.AudioColor))
            {
                AudioEventSettings? s = current.Clip;
                Gui.Label($"Event ID: {current.Id}");
                if (s is not null)
                {
                    Gui.Label($"Use As: {s.UseAs}");
                    Gui.Label($"Volume {s.Volume:0.00}, pitch {s.Pitch:0.00}{(s.Loop ? ", loops" : string.Empty)}");
                    Gui.Label(s.Spatial ? $"3D, {s.MinDistance:0.#} m to {s.MaxDistance:0.#} m" : "2D");
                    Gui.Label($"Bus: {s.Bus}");
                }
                Gui.Label("A clip's own event is edited in its Inspector.");
                if (Gui.Button("Select Clip"))
                    Selection.Set(new AssetRef(current.Path));
            }
        }

        // ------------------------------------------------------------
        // Add Variations
        // ------------------------------------------------------------
        private void OpenAdd()
        {
            _openAdd = true;
        }

        private void DrawAddModal(AudioEventEntry? current, AudioEventFile? draft)
        {
            bool open = _openAdd && current is not null && draft is not null;
            _openAdd = false;
            if (current is null || draft is null)
                return;
            HashSet<string> inEvent = draft.Variations.Select(v => AudioEventLibrary.ClipPath(v.Clip)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            _clipPicker.Filter = c => !inEvent.Contains(c.Path);
            if (_clipPicker.Popup("##ae_add_clip", "audio", _pickerAt, open) is not { Length: > 0 } guid)
                return;
            if (AssetBrowser.Current?.PathOf(guid) is { } path)
            {
                _driver.AddVariation(current.Guid, path);
                _expanded.Add(current.Guid);
            }
        }

        // ------------------------------------------------------------
        // ITagSource
        // ------------------------------------------------------------
        public IReadOnlyList<TagCount> UserTags() =>
            AudioEventLibrary.Entries.SelectMany(e => e.Tags).Where(t => !t.StartsWith('@')).GroupBy(t => t)
                .Select(g => new TagCount(g.Key, g.Count())).OrderByDescending(t => t.Count).ToList();

        public IReadOnlyList<TagCount> AttributeTags() => new[]
        {
            new TagCount("@kind:clip", AudioEventLibrary.Entries.Count(e => e.Kind == AudioEventKind.Clip)),
            new TagCount("@kind:variations", AudioEventLibrary.Entries.Count(e => e.Kind == AudioEventKind.Variations)),
            new TagCount("@state:unsaved", _driver.DirtyGuids.Count()),
            new TagCount("@state:clash", AudioEventLibrary.Entries.Count(e => e.IsClash)),
        };

        // ------------------------------------------------------------
        // Hook: XG_UI_TEST_AUDIO_EVENTS=<step>,... (one step every 30 frames from frame 60): select:<id>[/<variation>],
        // expand:<id>, search:<text>, play:<id>, bookmark:<id>, group:<n>, filter:<n>, add. Logs [AudioEvents].
        // ------------------------------------------------------------
        private void RunHook()
        {
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_AUDIO_EVENTS") is not { Length: > 0 } hook)
                return;
            _hookFrame++;
            string[] steps = hook.Split(',', StringSplitOptions.RemoveEmptyEntries);
            int step = (_hookFrame - 60) / 30;
            if (_hookFrame < 60 || (_hookFrame - 60) % 30 != 0 || step >= steps.Length)
                return;
            string s = steps[step];
            int colon = s.IndexOf(':');
            string verb = colon < 0 ? s : s[..colon];
            string arg = colon < 0 ? string.Empty : s[(colon + 1)..];
            AudioEventEntry? Named(string id) => AudioEventLibrary.FindId(id.Split('/')[0]);
            switch (verb)
            {
                case "select" when Named(arg) is { } e:
                    Select(e.Guid, arg.Contains('/') && int.TryParse(arg.Split('/')[1], out int v) ? v : -1);
                    break;
                case "expand" when Named(arg) is { } e:
                    _expanded.Add(e.Guid);
                    break;
                case "search":
                    _search.Type(arg);
                    break;
                case "play" when Named(arg) is { } e:
                    Select(e.Guid);
                    TogglePlay(e, e.File is not null ? _driver.Draft(e.Guid) : null);
                    break;
                case "bookmark" when Named(arg) is { } e:
                    PickerHistory.ToggleFavorite(HistoryKey, e.Guid);
                    break;
                case "bookmarksgroup":
                    _bookmarksGroup = arg != "off";
                    _options = 2;
                    break;
                case "group":
                    _group = Math.Clamp(int.TryParse(arg, out int g) ? g : 0, 0, _groups.Length - 1);
                    break;
                case "filter":
                    _filter = Math.Clamp(int.TryParse(arg, out int f) ? f : 0, 0, _filters.Length - 1);
                    break;
                case "add":
                    OpenAdd();
                    break;
            }
            Debug.Log($"[AudioEvents] Hook {s}: selected {(_selected is null ? "none" : AudioEventLibrary.Find(_selected)?.Id)}, {_rows.Count} rows, {_matching} matching, last pick '{_lastPickText}'");
        }
    }
}
