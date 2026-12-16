// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // A fixed row a front puts before the Directory top level and the Recent list (None, the current value, extra
    // choices). Key "" picks nothing (None), null makes the row a header.
    public readonly record struct PinnedRow(DrillRow Row, string? Key);

    // What a picker lists and how its rows look. The asset fields (AssetPicker) and Add Component are the two fronts.
    public interface IPickerSource
    {
        // History and remembered tab ("asset:material", "component").
        string HistoryKey { get; }
        IReadOnlyList<PickerItem> Items { get; }
        IReadOnlyList<PickerTab> Tabs { get; }
        ITagSource TagSource { get; }
        bool HasTag(PickerItem item, string tag);
        float Width { get; }
        float ListMaxHeight { get; }
        string SearchHint => "Search, @tag, +tag";
        // "[AssetPicker] material" for the hook log line.
        string LogLabel { get; }
        // Appended to the hook log line.
        string LogSuffix(int hidden) => string.Empty;
        // A pickable item's row (the picker sets Current and Star). sub: the folder shown in results and Recent.
        DrillRow RowOf(PickerItem item, string? sub, bool showSource);
        // A source's row on the Directory top level.
        DrillRow SourceRow(IGrouping<string, PickerItem> source, string label, int count, string current);
        void PinnedRows(List<PinnedRow> rows, string current)
        {
        }
        // Extra rows a search also lists first (choices that aren't items).
        void SearchExtras(List<PinnedRow> rows, string text, TagQuery query, string current)
        {
        }
        // "Use Selected": the key of the selected thing it may pick, or null.
        string? SelectedKey => null;
        string SelectedTooltip => string.Empty;
        // The dim note under the list when items were hidden (editor-only assets), or null.
        string? HiddenNote(int hidden) => null;
        string? HiddenTooltip => null;
        // The Directory tab's tooltip and icon, when the source's folders aren't directories (null: "By Directory").
        (string Label, Icon Icon)? DirectoryTab => null;
        // The header over a level's folder rows (null: "Folders"); paths are the folders' full paths.
        string? FoldersHeader(IReadOnlyList<string> paths) => null;
        // A folder row as the source wants it drawn (its own label, icon or tooltip); the default row otherwise.
        DrillRow FolderRow(string path, DrillRow row) => row;
    }

    // The standard picker popup: a TagField search (text plus @tag / +tag chips, any search lists every match as one
    // Results list), a vertical tab strip (Recent, Favorites, By Directory, By Namespace, as the source offers), drill
    // rows with a star per pickable row, and fixed rows from the front. One instance per field or host: it keeps the
    // search, the tab and the browsed levels.
    public sealed class ItemPicker
    {
        private const float StripGap = 4.0f;

        private enum TargetKind
        {
            None,
            Pick,
            Source,
            Folder,
            Back,
        }

        private readonly record struct Target(TargetKind Kind, string Value = "", string Source = "");

        private readonly TagField _search;
        private readonly List<DrillRow> _rows = new();
        private readonly List<Target> _targets = new();
        private readonly List<PinnedRow> _pinned = new();
        private PickerLevel? _level;
        private PickerLevel? _namespaceLevel;
        private PickerTab _tab = PickerTab.Directory;
        private bool _tabLoaded;
        private bool _scrollToCurrent;
        private int _hidden;
        private int _results;
        private int _testLogFrames;
        private string? _testPick;
        private string? _testStar;
        private IReadOnlyList<PickerItem>? _namespaceFor;
        private List<PickerItem> _namespaceItems = new();

        public ItemPicker(string id) => _search = new TagField(id + "_search", TagFieldMode.Search);

        public bool IsOpen { get; private set; }
        public PickerTab Tab => _tab;

        // Opens the popup (call from the same ID scope as DrawPopup). resetLevel starts the drill at the top.
        public void Open(string popupId, bool resetLevel)
        {
            _search.Clear(true);
            if (resetLevel)
            {
                _level = null;
                _namespaceLevel = null;
            }
            _scrollToCurrent = true;
            _tabLoaded = false;
            Gui.OpenPopup(popupId);
        }

        // Hook options from "name=value" parts (a part without '=' continues the previous value, so "search=@source:kit" survives
        // splitting on ':').
        public static Func<string, string?> HookOptions(IEnumerable<string> parts)
        {
            Dictionary<string, string> options = new(StringComparer.Ordinal);
            string? last = null;
            foreach (string part in parts)
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && !part[..eq].Contains('@'))
                {
                    last = part[..eq];
                    options[last] = part[(eq + 1)..];
                }
                else if (last is not null)
                    options[last] += ":" + part;
            }
            return name => options.TryGetValue(name, out string? value) ? value : null;
        }

        // Hook options: tab=recent|fav|dir|ns, drill=<Source>/<folder>/... (ns: <Namespace>/<...>), search=<text @tag +tag>,
        // star=<item name>, pick=<item name>. Logs the rows a few frames later.
        public void ApplyTest(IPickerSource source, Func<string, string?> option)
        {
            LoadTab(source);
            if (option("tab") is string tab)
                SetTab(source, tab switch { "recent" => PickerTab.Recent, "fav" or "favorites" => PickerTab.Favorites, "ns" or "namespace" => PickerTab.Namespace, _ => PickerTab.Directory });
            if (option("drill") is string drill)
            {
                string[] parts = drill.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (_tab == PickerTab.Namespace)
                {
                    List<PickerItem> items = NamespaceItems(source);
                    if (items.Count > 0)
                        _namespaceLevel = PickerModel.Collapse(items, new PickerLevel(PickerModel.NamespaceSource, string.Join('/', parts)));
                }
                else
                    foreach (IGrouping<string, PickerItem> group in PickerModel.Sources(source.Items))
                    {
                        if (parts.Length == 0 || !string.Equals(group.First().SourceLabel, parts[0], StringComparison.OrdinalIgnoreCase))
                            continue;
                        string root = PickerModel.RootOf(group);
                        string folder = string.Join('/', new[] { root }.Concat(parts.Skip(1)).Where(p => p.Length > 0));
                        _level = PickerModel.Collapse(group, new PickerLevel(group.Key, folder));
                    }
            }
            if (option("search") is string search)
            {
                List<string> free = new();
                foreach (string word in search.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (word.StartsWith('+'))
                        _search.AddChip(word[1..], true);
                    else if (word.StartsWith('@'))
                        _search.AddChip(word.Contains(':') ? word : word[1..], false);
                    else
                        free.Add(word);
                }
                if (free.Count > 0)
                    _search.Type(string.Join(' ', free), 2);
            }
            _testStar = option("star");
            _testPick = option("pick");
            _testLogFrames = 12;
        }

        // Draws the popup when it is open; returns the picked key ("" = None) or null.
        public string? DrawPopup(string popupId, Vector2 position, IPickerSource source, string current)
        {
            float width = source.Width;
            using var popup = Gui.Popup(popupId, position, new Vector2(width, 0.0f));
            IsOpen = popup.IsOpen;
            if (!popup.IsOpen)
                return null;
            LoadTab(source);
            string? picked = null;
            IReadOnlyList<PickerItem> items = source.Items;
            List<IGrouping<string, PickerItem>> sources = PickerModel.Sources(items);
            Gui.Space(4.0f);
            using (Gui.Horizontal())
            {
                Gui.Space(2.0f);
                using (Gui.Vertical())
                    _search.OnSearchGUI(source.TagSource, source.SearchHint);
            }
            if (source.SelectedKey is string selected)
            {
                using (Gui.Horizontal())
                {
                    Gui.Space(2.0f);
                    if (Gui.Button("Use Selected"))
                        picked = selected;
                    Gui.Tooltip(source.SelectedTooltip);
                }
            }

            string text = _search.SearchText;
            bool searching = !_search.Query.IsEmpty || text.Length > 0;
            _rows.Clear();
            _targets.Clear();
            _hidden = 0;
            List<(string Label, PickerLevel? Level)>? stops = null;
            string state;
            if (searching)
            {
                BuildResults(source, items, text, current);
                state = $"results {_results} for '{_search.Query.Logic(text)}'";
            }
            else
            {
                switch (_tab)
                {
                    case PickerTab.Recent:
                        BuildList(source, PickerModel.ByKeys(items, PickerHistory.Get(source.HistoryKey).Recent), current, "Recent", true,
                            "Nothing picked yet");
                        state = "recent";
                        break;
                    case PickerTab.Favorites:
                        BuildList(source, PickerModel.Favorites(items, PickerHistory.Get(source.HistoryKey).Favorites), current, "Favorites", false,
                            "No favorites yet: star a row to add it");
                        state = "favorites";
                        break;
                    case PickerTab.Namespace:
                    {
                        List<PickerItem> spaces = NamespaceItems(source);
                        PickerLevel level = _namespaceLevel ?? (spaces.Count > 0 ? PickerModel.Collapse(spaces, new PickerLevel(PickerModel.NamespaceSource, string.Empty)) : default);
                        _namespaceLevel = level;
                        if (spaces.Count > 0)
                        {
                            stops = PickerModel.Stops(spaces, level, null);
                            BuildFolder(source, spaces, level.Folder, current, stops, false);
                        }
                        state = level.Folder.Length > 0 ? $"namespace {level.Folder.Replace('/', '.')}" : "namespaces";
                        break;
                    }
                    default:
                        if (_level is { } at && sources.FirstOrDefault(s => s.Key == at.Source) is { } browsed)
                        {
                            stops = PickerModel.Stops(browsed, at);
                            BuildFolder(source, browsed, at.Folder, current, stops, true);
                            state = $"folder {at.Source}:{at.Folder}";
                        }
                        else
                        {
                            _level = null;
                            BuildTop(source, sources, current);
                            state = "sources";
                        }
                        break;
                }
            }

            IReadOnlyList<PickerTab> tabs = source.Tabs;
            bool strip = tabs.Count > 1;
            float listWidth = strip ? width - SideTabs.StripSize - StripGap : width;
            float rowsHeight = 4.0f;
            foreach (DrillRow row in _rows)
                rowsHeight += AssetDrillPopup.HeightOf(row) + AssetDrillPopup.RowGap;
            float listHeight = MathF.Min(rowsHeight, source.ListMaxHeight);
            string? hiddenNote = _hidden > 0 ? source.HiddenNote(_hidden) : null;
            float contentHeight = AssetDrillPopup.RowHeight + 4.0f + listHeight + (hiddenNote is not null ? AssetDrillPopup.RowHeight + 4.0f : 0.0f);
            float stripHeight = MathF.Max(contentHeight, tabs.Count * (SideTabs.TabSize + SideTabs.TabGap) + 16.0f);
            DrillResult result;
            using (Gui.Horizontal(0.0f))
            {
                if (strip)
                {
                    DrawTabs(source, tabs, stripHeight);
                    Gui.Space(StripGap);
                }
                using (Gui.Vertical())
                {
                    float lineWidth = listWidth - 8.0f;
                    if (searching)
                        AssetDrillPopup.DrawLogicLine("##picker_logic", lineWidth, $"Results ({_results})", _search.Query.Logic(text));
                    else if (stops is not null)
                    {
                        List<string> crumbs = stops.Select(s => s.Label).ToList();
                        int jump = AssetDrillPopup.DrawBreadcrumb("##picker_crumbs", lineWidth, crumbs,
                            i => i == 0 && _tab == PickerTab.Directory ? "Back to every source" : $"Back to {crumbs[i]}");
                        if (jump >= 0 && jump < stops.Count)
                            SetLevel(stops[jump].Level);
                    }
                    else
                        AssetDrillPopup.DrawBreadcrumb("##picker_crumbs", lineWidth, new[] { _tab switch
                        {
                            PickerTab.Recent => "Recent",
                            PickerTab.Favorites => "Favorites",
                            PickerTab.Namespace => "Namespaces",
                            _ => "Sources",
                        } });
                    result = AssetDrillPopup.DrawList("##picker_list", _rows, listWidth, source.ListMaxHeight, ref _scrollToCurrent);
                    if (hiddenNote is not null)
                    {
                        using var canvas = Gui.Canvas("##picker_hidden", new Vector2(lineWidth, AssetDrillPopup.RowHeight));
                        canvas.Draw.Text(new Vector2(8.0f, MathF.Round((AssetDrillPopup.RowHeight - Gui.MeasureText(hiddenNote).y) * 0.5f)), Style.Color(StyleColor.TextDim), hiddenNote);
                        Gui.HitArea("##picker_hidden_hit", Rect.FromXYWH(0.0f, 0.0f, lineWidth, AssetDrillPopup.RowHeight));
                        if (source.HiddenTooltip is string tip)
                            Gui.Tooltip(tip);
                    }
                }
            }

            if (result.Action != DrillAction.None && result.Row < _targets.Count)
                picked ??= Act(source, sources, result, _targets[result.Row]);
            if (_testLogFrames > 0 && --_testLogFrames == 0)
            {
                if (_testStar is string star && FindTarget(star) is { } starKey)
                    PickerHistory.ToggleFavorite(source.HistoryKey, starKey);
                Debug.Log($"{source.LogLabel}: {state}, {_rows.Count} rows ({string.Join(", ", _rows.Where(r => r.Kind == DrillRowKind.Choice).Take(12).Select(r => r.Label + (r.EditorOnly ? " [E]" : string.Empty)))})"
                    + source.LogSuffix(_hidden));
                if (_testPick is string pick && FindTarget(pick) is { } pickKey)
                    picked = pickKey;
            }
            if (picked is not null)
            {
                PickerHistory.Picked(source.HistoryKey, picked);
                Gui.ClosePopup();
            }
            return picked;
        }

        private string? FindTarget(string label)
        {
            for (int i = 0; i < _rows.Count; i++)
                if (_targets[i].Kind == TargetKind.Pick && _targets[i].Value.Length > 0 && string.Equals(_rows[i].Label, label, StringComparison.OrdinalIgnoreCase))
                    return _targets[i].Value;
            return null;
        }

        private string? Act(IPickerSource source, List<IGrouping<string, PickerItem>> sources, DrillResult result, Target target)
        {
            if (result.Action == DrillAction.Star)
            {
                if (target.Kind == TargetKind.Pick && target.Value.Length > 0)
                    PickerHistory.ToggleFavorite(source.HistoryKey, target.Value);
                return null;
            }
            switch (target.Kind)
            {
                case TargetKind.Pick:
                    return target.Value;
                case TargetKind.Source:
                case TargetKind.Folder:
                {
                    if (target.Kind == TargetKind.Folder)
                        _search.Clear(false);
                    PickerLevel next = new(target.Source, target.Value);
                    if (_tab == PickerTab.Namespace)
                        SetLevel(PickerModel.Collapse(NamespaceItems(source), next));
                    else
                        SetLevel(sources.FirstOrDefault(s => s.Key == target.Source) is { } into ? PickerModel.Collapse(into, next) : next);
                    break;
                }
                case TargetKind.Back:
                    if (_tab == PickerTab.Namespace)
                    {
                        if (_namespaceLevel is { } ns && NamespaceItems(source) is { Count: > 0 } spaces && PickerModel.Stops(spaces, ns, null) is { Count: > 1 } up)
                            SetLevel(up[^2].Level);
                    }
                    else if (_level is { } back && sources.FirstOrDefault(s => s.Key == back.Source) is { } from && PickerModel.Stops(from, back) is { Count: > 1 } path)
                        SetLevel(path[^2].Level);
                    else
                        SetLevel(null);
                    break;
            }
            return null;
        }

        private void DrawTabs(IPickerSource source, IReadOnlyList<PickerTab> tabs, float height)
        {
            List<SideTab> strip = new(tabs.Count);
            int selected = 0;
            for (int i = 0; i < tabs.Count; i++)
            {
                (string tip, Icon icon) = tabs[i] switch
                {
                    PickerTab.Recent => ("Recent", Icon.Clock),
                    PickerTab.Favorites => ("Favorites", Icon.Star),
                    PickerTab.Namespace => ("By Namespace", Icon.Code),
                    _ => source.DirectoryTab ?? ("By Directory", Icon.Folder),
                };
                strip.Add(new SideTab(tip, icon) { DividerBefore = tabs[i] is PickerTab.Directory or PickerTab.Namespace && i > 0 && tabs[i - 1] is PickerTab.Recent or PickerTab.Favorites });
                if (tabs[i] == _tab)
                    selected = i;
            }
            int before = selected;
            SideTabs.Draw("##picker_tabs", height, TabEdge.Left, strip, ref selected);
            if (selected != before && selected >= 0 && selected < tabs.Count)
            {
                SetTab(source, tabs[selected]);
                _search.Clear(false);
            }
        }

        private void LoadTab(IPickerSource source)
        {
            if (_tabLoaded)
                return;
            _tabLoaded = true;
            IReadOnlyList<PickerTab> tabs = source.Tabs;
            PickerTab? stored = PickerHistory.TabOf(source.HistoryKey);
            _tab = stored is PickerTab tab && tabs.Contains(tab) ? tab : tabs.Contains(PickerTab.Directory) ? PickerTab.Directory : tabs.FirstOrDefault();
        }

        private void SetTab(IPickerSource source, PickerTab tab)
        {
            _tab = tab;
            _scrollToCurrent = true;
            PickerHistory.SetTab(source.HistoryKey, tab);
        }

        private void SetLevel(PickerLevel? level)
        {
            if (_tab == PickerTab.Namespace)
                _namespaceLevel = level;
            else
                _level = level;
            _scrollToCurrent = true;
        }

        private List<PickerItem> NamespaceItems(IPickerSource source)
        {
            IReadOnlyList<PickerItem> items = source.Items;
            if (!ReferenceEquals(items, _namespaceFor))
            {
                _namespaceFor = items;
                _namespaceItems = PickerModel.ByNamespace(items);
            }
            return _namespaceItems;
        }

        private void AddHeader(string label)
        {
            _rows.Add(new DrillRow(DrillRowKind.Header, label));
            _targets.Add(default);
        }

        private void AddPinned(IPickerSource source, string current)
        {
            _pinned.Clear();
            source.PinnedRows(_pinned, current);
            foreach (PinnedRow row in _pinned)
            {
                _rows.Add(row.Row);
                _targets.Add(row.Key is null ? default : new Target(TargetKind.Pick, row.Key));
            }
        }

        private void AddItem(IPickerSource source, PickerItem item, string current, string? sub, bool showSource)
        {
            DrillRow row = source.RowOf(item, sub, showSource) with
            {
                Current = string.Equals(item.Key, current, StringComparison.OrdinalIgnoreCase),
                Star = PickerHistory.IsFavorite(source.HistoryKey, item.Key),
            };
            _rows.Add(row);
            _targets.Add(new Target(TargetKind.Pick, item.Key));
        }

        private void BuildTop(IPickerSource source, List<IGrouping<string, PickerItem>> sources, string current)
        {
            AddPinned(source, current);
            bool header = false;
            foreach (IGrouping<string, PickerItem> group in sources)
            {
                int allowed = group.Count(i => i.Pickable);
                _hidden += group.Count() - allowed;
                if (allowed == 0)
                    continue;
                if (!header)
                    AddHeader("Sources");
                header = true;
                PickerLevel opens = PickerModel.Collapse(group, new PickerLevel(group.Key, PickerModel.RootOf(group)));
                _rows.Add(source.SourceRow(group, PickerModel.Stops(group, opens)[^1].Label, allowed, current));
                _targets.Add(new Target(TargetKind.Source, PickerModel.RootOf(group), group.Key));
            }
        }

        private void BuildFolder(IPickerSource source, IEnumerable<PickerItem> group, string folder, string current, List<(string Label, PickerLevel? Level)> stops, bool directory)
        {
            PickerItem first = group.First();
            if (directory || stops.Count > 1)
            {
                _rows.Add(new DrillRow(DrillRowKind.Back, $"Back to {(stops.Count > 1 ? stops[^2].Label : directory ? "Sources" : first.SourceLabel)}"));
                _targets.Add(new Target(TargetKind.Back));
            }
            PickerFolder listed = PickerModel.List(group, folder);
            _hidden = listed.Hidden;
            PickerItem? currentItem = group.FirstOrDefault(i => string.Equals(i.Key, current, StringComparison.OrdinalIgnoreCase));
            if (listed.Folders.Count > 0)
                AddHeader(directory ? source.FoldersHeader(listed.Folders.Keys.Select(n => folder.Length == 0 ? n : folder + "/" + n).ToList()) ?? "Folders" : "Namespaces");
            foreach ((string name, int count) in listed.Folders)
            {
                string path = folder.Length == 0 ? name : folder + "/" + name;
                string opens = PickerModel.Collapse(group, new PickerLevel(first.SourceKey, path)).Folder;
                string label = opens.Length > path.Length ? name + opens[path.Length..] : name;
                if (!directory)
                    label = label.Replace('/', '.');
                DrillRow folderRow = new(DrillRowKind.Choice, label, directory ? Icon.Folder : Icon.Code, Style.Color(directory ? StyleColor.IconObject : StyleColor.Icon), count.ToString(),
                    directory ? path : path.Replace('/', '.'), Pick: false, Drill: true,
                    InPath: currentItem is not null && PickerModel.IsUnder(currentItem.Path, path), EditorOnly: directory && AssetScope.IsEditorOnly(path, true));
                _rows.Add(directory ? source.FolderRow(path, folderRow) : folderRow);
                _targets.Add(new Target(TargetKind.Folder, path, first.SourceKey));
            }
            if (listed.Here.Count > 0)
            {
                string relative = PickerModel.RelativeFolder(PickerModel.RootOf(group), folder);
                AddHeader(!directory ? (folder.Length == 0 ? first.SourceLabel : folder.Replace('/', '.'))
                    : relative.Length == 0 ? first.SourceLabel : first.SourceLabel + "/" + relative);
            }
            foreach (PickerItem item in listed.Here)
                AddItem(source, item, current, null, false);
        }

        private void BuildList(IPickerSource source, List<PickerItem> items, string current, string header, bool pinned, string empty)
        {
            if (pinned)
                AddPinned(source, current);
            if (_rows.Count > 0)
                AddHeader(header);
            if (items.Count == 0)
            {
                _rows.Add(new DrillRow(DrillRowKind.Back, empty, Pick: false));
                _targets.Add(default);
                return;
            }
            foreach (PickerItem item in items)
                AddItem(source, item, current, PickerModel.FolderOf(item.Path), true);
        }

        private void BuildResults(IPickerSource source, IReadOnlyList<PickerItem> items, string text, string current)
        {
            _results = 0;
            TagQuery query = _search.Query;
            _pinned.Clear();
            source.SearchExtras(_pinned, text, query, current);
            foreach (PinnedRow row in _pinned)
            {
                _rows.Add(row.Row);
                _targets.Add(row.Key is null ? default : new Target(TargetKind.Pick, row.Key));
                _results++;
            }
            foreach (IGrouping<string, PickerItem> group in PickerModel.Sources(items))
            {
                foreach (PickerItem item in group.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase))
                {
                    if (!PickerModel.MatchesText(item, text) || !query.MatchesAll(tag => source.HasTag(item, tag)))
                        continue;
                    if (!item.Pickable)
                    {
                        _hidden++;
                        continue;
                    }
                    AddItem(source, item, current, PickerModel.FolderOf(item.Path), true);
                    _results++;
                }
            }
        }
    }
}
