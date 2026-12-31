// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // Editor Navigator: the project's content browser. One panel with a browse section (Directory tree, Tags filter or
    // Search) and the asset grid, side by side when the panel is wide and stacked otherwise. Back/forward walk the
    // runtime history of locations; bookmarks (saved searches and items) are shared through ProjectSettings.
    [PanelTool("Navigator", Icon = "Folder", Unique = true, Priority = 30, Tooltip = "Project content browser")]
    public sealed class NavigatorPanel : Panel, IPanelTool, IContextMenuTool, IPersistentPanel
    {
        private enum OptionTab { None, View, Filter, Sort }
        private enum SortMode { None, Type, Status, User }
        private enum ViewSize { Details, Small, Medium, Large }
        private enum DetailColumn { Name, Type, Size, Modified }

        private readonly struct GridItem
        {
            public GridItem(AssetEntry? entry, bool up, AssetItem? item = null)
            {
                Entry = entry;
                Up = up;
                Item = item;
            }

            public AssetEntry? Entry { get; }
            public bool Up { get; }
            // An imported item of the model Entry (shown under it while the model is expanded).
            public AssetItem? Item { get; }
            public bool IsItem => Item is not null;
            public string Key => Item is null ? Entry?.RelPath ?? string.Empty : $"{Entry!.RelPath}#{Item.Guid}";
        }

        // Models whose imported items are listed under them (runtime only).
        private readonly HashSet<string> _expandedModels = new(StringComparer.OrdinalIgnoreCase);

        private static bool HasItems(AssetEntry entry) => entry.Kind == AssetKind.Mesh && ModelEditorPanel.IsModel(entry.RelPath);

        private static string ItemLabel(AssetItem item) => item.Kind == MeshAssets.HierarchyKind ? "Hierarchy" : item.Path.Replace("/", " / ");

        private static string ItemKindLabel(AssetItem item) => item.Kind == MeshAssets.HierarchyKind ? "Hierarchy" : "Submesh";

        // Plain chips must all be on the item, one of the + chips too (when there are any); attribute chips never match items.
        private static bool ItemMatches(TagQuery query, IReadOnlyList<string> tags)
        {
            if (query.IsEmpty || query.Chips.Any(c => c.IsAttribute) || tags.Count == 0)
                return false;
            bool Has(string tag) => tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            List<TagChip> or = query.Chips.Where(c => c.Or).ToList();
            return query.Chips.Where(c => !c.Or).All(c => Has(c.Tag)) && (or.Count == 0 || or.Any(c => Has(c.Tag)));
        }

        // The items to list under a model: every imported item while it is expanded; in Tags mode, the items the query
        // matches even when it is collapsed.
        private IEnumerable<AssetItem> ItemsUnder(AssetEntry entry)
        {
            if (!HasItems(entry) || ProjectService.Assets is not { } assets)
                yield break;
            bool expanded = _expandedModels.Contains(entry.RelPath);
            bool tagMode = _mode == NavigatorMode.Tags && !_tagInput.Query.IsEmpty;
            foreach (AssetItem item in assets.ItemsOf(entry.RelPath).Where(i => !i.Missing).OrderBy(i => i.Kind == MeshAssets.HierarchyKind ? 0 : 1).ThenBy(i => i.Path, StringComparer.Ordinal))
                if (expanded || (tagMode && ItemMatches(_tagInput.Query, assets.ItemTagsOf(entry.RelPath, item.Guid))))
                    yield return item;
        }

        private void AddWithItems(List<GridItem> items, AssetEntry entry)
        {
            items.Add(new GridItem(entry, false));
            foreach (AssetItem item in ItemsUnder(entry))
                items.Add(new GridItem(entry, false, item));
        }

        private readonly struct Section
        {
            public Section(string title, Icon icon, Color32 color)
            {
                Title = title;
                Icon = icon;
                Color = color;
                Items = new List<GridItem>();
            }

            public string Title { get; }
            public Icon Icon { get; }
            public Color32 Color { get; }
            public List<GridItem> Items { get; }
        }

        private readonly struct TreeRow
        {
            public TreeRow(string path, string name, int depth, bool hasChildren)
            {
                Path = path;
                Name = name;
                Depth = depth;
                HasChildren = hasChildren;
            }

            public string Path { get; }
            public string Name { get; }
            public int Depth { get; }
            public bool HasChildren { get; }
        }

        private const float RowHeight = 20.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;
        private const float SegButton = 24.0f;
        private const float SegHeight = 22.0f;
        private const float OptionRowHeight = 26.0f;
        private const float TileGap = 6.0f;
        private static readonly Color32 _sectionBg = new(58, 58, 58, 255);
        private const float WideRatio = 1.6f;
        private const float WideMinWidth = 560.0f;
        private const string BookmarksPopupId = "nav_bookmarks";
        private const string AllTagsPopupId = "nav_all_tags";
        private const string ContextPopupId = "nav_context";
        private const string KindMorePopupId = "nav_kind_more";
        private const string EditTagsModalId = "nav_edit_tags";
        private const string TagModalId = "nav_tag";

        private static readonly AssetKind[] _filterKinds =
        {
            AssetKind.Script, AssetKind.Image, AssetKind.Material, AssetKind.Shader, AssetKind.Mesh, AssetKind.Archetype, AssetKind.Prefab, AssetKind.Pipeline, AssetKind.RenderTexture, AssetKind.Mood, AssetKind.PhysicsMaterial, AssetKind.Navmesh, AssetKind.ControlProfile, AssetKind.ChoreoGraph, AssetKind.DispatchGraph, AssetKind.Step, AssetKind.UIDocument, AssetKind.UITheme, AssetKind.Font, AssetKind.Audio, AssetKind.Scene, AssetKind.Text, AssetKind.Document, AssetKind.KitAssembly, AssetKind.Other,
        };

        private readonly NavigatorHistory _history = new();
        private readonly TagField _tagInput = new("##nav_tags");
        private readonly AutoCompleteField _pathField = new("##nav_path");
        private readonly TagField _editTags = new("##nav_edit_tag", TagFieldMode.Asset);
        private readonly TextBuffer _searchText = new(256);
        private readonly TextBuffer _gridSearch = new(256);
        private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase) { AssetIndex.RootFolder, AssetIndex.KitsFolder };
        private readonly List<TreeRow> _treeRows = new();
        private readonly List<Section> _sections = new();
        private readonly List<AssetEntry> _base = new();
        private readonly int[] _kindCounts = new int[Enum.GetValues<AssetKind>().Length];
        private readonly Dictionary<(string, int), string> _ellipsized = new();

        private readonly TextBuffer _tagRenameText = new(128);
        private readonly TextBuffer _tagDescriptionText = new(256);

        private AssetDatabase? _db;
        private int _seenIndexVersion = -1;
        private AssetIndex? _index;
        private AssetTags? _tags;
        private Bookmarks? _bookmarks;
        private ListState _treeList;
        private NavigatorMode _mode = NavigatorMode.Directory;
        private string _folder = AssetIndex.RootFolder;

        // The folder the grid shows ("Assets/...").
        public string Folder => _folder;

        public System.Text.Json.Nodes.JsonObject? SaveState() => new()
        {
            ["mode"] = _mode.ToString(),
            ["folder"] = _folder,
            ["view"] = _view.ToString(),
            ["sort"] = _sort.ToString(),
            ["kinds"] = _kinds,
            ["detailSort"] = _sortColumn.ToString(),
            ["detailDescending"] = _sortDescending,
            ["browseWidth"] = MathF.Round(_browseWidth),
            ["gridHeight"] = MathF.Round(_gridHeight),
            ["expanded"] = LayoutState.Array(_expanded),
        };

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            _mode = LayoutState.Enum(state, "mode", _mode);
            _folder = AssetIndex.Normalize(LayoutState.Text(state, "folder", _folder));
            _view = LayoutState.Enum(state, "view", _view);
            _sort = LayoutState.Enum(state, "sort", _sort);
            _kinds = LayoutState.Integer(state, "kinds", _kinds);
            _sortColumn = LayoutState.Enum(state, "detailSort", _sortColumn);
            _sortDescending = LayoutState.Flag(state, "detailDescending", _sortDescending);
            _browseWidth = LayoutState.Number(state, "browseWidth", _browseWidth);
            _gridHeight = LayoutState.Number(state, "gridHeight", _gridHeight);
            foreach (string folder in LayoutState.Texts(state, "expanded"))
                _expanded.Add(folder);
            _pathField.SetText(_folder, false);
        }
        private string? _pathError;
        private string? _selected;
        private int _kinds;
        private OptionTab _option = OptionTab.None;
        private SortMode _sort = SortMode.None;
        private ViewSize _view = ViewSize.Medium;
        private DetailColumn _sortColumn = DetailColumn.Name;
        private bool _sortDescending;
        private bool _filterBookmarked;
        private bool _filterRecent;
        private bool _filterUntagged;
        private bool _searchDirty;
        private bool _sideBySide = true;
        private bool _candidateSide = true;
        private int _candidateFrames;
        private float _browseWidth = 260.0f;
        private float _gridHeight = 220.0f;

        private bool _openBookmarks;
        private int _openBookmarksIn;
        private bool _openAllTags;
        private bool _openKindMore;
        private Rect _kindMoreRect;
        private readonly ContextMenuHost _contextMenu = new(ContextPopupId);
        private int _contextSection = -1;
        private string? _contextHook;
        private int _contextHookIn;
        private bool _openEditTags;
        private string? _editTagsPath;
        private string? _typeTags;
        private string? _pendingFolder;
        private int _typeTagsIn;
        private bool _openTag;
        private bool _tagConfirmDelete;
        private string? _tagEdit;

        public override string Title => "Navigator";

        public int InstanceIndex { get; set; }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        // Context menu sources: a tile or Details row ("navigator.item", target = the AssetRef) and the empty space of
        // the grid ("navigator.background", target = the current folder's AssetRef).
        public const string ItemMenu = "navigator.item";
        public const string BackgroundMenu = "navigator.background";

        public string ContextMenuGroup => "Asset";

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            ReferenceEquals(context.Owner, this) && context.Source == ItemMenu && context.TryGet(out AssetRef _)
                ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (!context.TryGet(out AssetRef target))
                return;
            string path = target.Path;
            AssetEntry? entry = _index?.Find(path);
            bool canTag = entry is { IsFolder: false };
            if (xg.editor.SceneAsset.IsScene(path))
            {
                bool loaded = SceneManager.Scenes.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase));
                menu.Item("Load Additive", Icon.Scene, () => SceneManager.LoadAdditive(path), ContextMenu.EntryType.Button, !PlayMode.IsActive && !loaded,
                    PlayMode.IsActive ? "Stop play mode first" : loaded ? "Already open" : "Loads the scene next to the open ones");
            }
            menu.Item("Edit Tags...", Icon.Tag, () => OpenEditTags(path), ContextMenu.EntryType.Button, canTag, canTag ? null : "Folders have no tags");
            bool bookmarked = _bookmarks?.IsBookmarked(path) ?? false;
            menu.Toggle("Bookmark", Icon.Star, bookmarked, on =>
            {
                if (on)
                    _bookmarks?.AddItem(path);
                else
                    _bookmarks?.RemoveItem(path);
            }, _bookmarks is not null, keywords: "favorite remove");
            menu.Item(FileManager.MenuLabel, Icon.Folder, () => FileManager.Reveal(entry!.FullPath), ContextMenu.EntryType.Button, entry is not null);
        }

        // Selects an asset or folder in the grid (one that was just created).
        public void SelectPath(string relPath) => _selected = relPath;

        // Opens the Edit tags modal for an asset.
        public void OpenEditTags(string relPath)
        {
            _editTagsPath = relPath;
            _openEditTags = true;
        }

        // Opens a context menu after the given number of frames (test hook): an asset path for its item menu, or
        // "empty" for the grid's background menu.
        public void OpenContextMenu(string target, int frames)
        {
            _contextHook = target;
            _contextHookIn = Math.Max(frames, 1);
        }

        // Opens a context menu at the mouse cursor, or at position (results draw space) for test hooks.
        private void OpenContextMenu(string source, string path, int section, Vector2? position = null)
        {
            _contextSection = section;
            ContextMenuContext context = new(source, new object[] { new AssetRef(path) }, this);
            if (position is Vector2 at)
                _contextMenu.Open(context, at);
            else
                _contextMenu.Open(context);
        }
        public override string? MenuPath => "General/Navigator";
        public override DockSlot Slot => Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_DOCK")?.ToLowerInvariant() switch
        {
            "center" => DockSlot.Center,
            "right" => DockSlot.Right,
            "left" => DockSlot.Left,
            _ => DockSlot.Bottom,
        };
        public override Icon PanelIcon => Icon.Project;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public NavigatorPanel()
        {
            _pathField.Source = SuggestFolders;
        }

        // ------------------------------------------------------------
        // Test hooks (XG_UI_TEST_NAV_*)
        // ------------------------------------------------------------
        public void SetMode(string mode) => ApplyState(CurrentState() with { Mode = NavigatorState.ParseMode(mode) }, true);

        public void SetTags(string query)
        {
            _tagInput.SetQuery(query);
            ApplyState(CurrentState() with { Mode = NavigatorMode.Tags, Tags = _tagInput.Query.ToString() }, true);
        }

        public void TypeTags(string text, int frames)
        {
            _typeTags = text;
            _typeTagsIn = frames;
        }

        public void OpenBookmarks(int frames) => _openBookmarksIn = Math.Max(frames, 1);

        public void SetSort(string sort) => _sort = sort.ToLowerInvariant() == "type" ? SortMode.Type : SortMode.None;

        public void SetOptions(string option) => _option = option.ToLowerInvariant() switch
        {
            "view" => OptionTab.View,
            "filter" => OptionTab.Filter,
            "sort" => OptionTab.Sort,
            _ => OptionTab.None,
        };

        public void SetView(string view)
        {
            if (Enum.TryParse(view, true, out ViewSize parsed))
                _view = parsed;
        }

        // "<column>[:desc]", e.g. "size:desc".
        public void SetDetailSort(string sort)
        {
            string[] parts = sort.Split(':');
            if (Enum.TryParse(parts[0], true, out DetailColumn column))
                _sortColumn = column;
            _sortDescending = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
        }

        public void SetFolder(string folder)
        {
            if (_index is null)
                _pendingFolder = folder;
            else
                Navigate(folder);
        }

        public void SetKinds(string kinds)
        {
            _kinds = 0;
            foreach (string name in kinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (TryParseKind(name, out AssetKind kind))
                    _kinds |= 1 << (int)kind;
        }

        // ------------------------------------------------------------
        // Asset drag (to the Scene view, the Hierarchy and asset fields)
        // ------------------------------------------------------------
        private const float DragThreshold = 5.0f;

        private sealed class AssetPress
        {
            public AssetPress(AssetRef asset, AssetEntry entry, string label) => (Asset, Entry, Label) = (asset, entry, label);

            public AssetRef Asset { get; }
            public string Label { get; }
            public AssetEntry Entry { get; }
            public Vector2? Start { get; set; }
            public bool Moving { get; set; }
        }

        private AssetPress? _press;

        // Turns a press on a file tile or row into a drag once it moves; releases it when the button comes up (the
        // target under the mouse takes it) and cancels it on Escape.
        private void UpdateAssetDrag()
        {
            if (_press is not { } press)
                return;
            if (!press.Moving)
            {
                if (!Gui.MouseDown(0))
                {
                    _press = null;
                    return;
                }
                Vector2 mouse = Gui.MousePosition;
                press.Start ??= mouse;
                Vector2 delta = mouse - press.Start.Value;
                if (MathF.Abs(delta.x) + MathF.Abs(delta.y) < DragThreshold)
                    return;
                press.Moving = true;
                DragPayload.Begin("navigator", new object[] { press.Asset }, press.Label, AssetIndex.IconOf(press.Entry.Kind), AssetIndex.IconColorOf(press.Entry.Kind),
                    AssetThumbnails.Get(press.Entry));
                return;
            }
            if (!DragPayload.IsDragging || DragPayload.Source != "navigator")
            {
                _press = null;
                return;
            }
            if (Gui.KeyPressed(Key.Escape, false))
            {
                DragPayload.Cancel();
                _press = null;
                return;
            }
            if (Gui.MouseDown(0))
                return;
            DragPayload.Release();
            _press = null;
        }

        // ------------------------------------------------------------
        // Frame
        // ------------------------------------------------------------
        protected override void OnGUI()
        {
            UpdateAssetDrag();
            if (!EnsureProject())
            {
                Gui.Space(8.0f);
                using (Gui.Horizontal())
                {
                    Gui.Space(8.0f);
                    Gui.Label("Open a project to browse its assets.");
                }
                return;
            }

            if (_index!.Version != _seenIndexVersion)
            {
                _seenIndexVersion = _index.Version;
                AssetThumbnails.Clear();
                if (!_index.IsDirectory(_folder))
                    _folder = AssetIndex.RootFolder;
            }
            TickHooks();
            BuildResults();

            Vector2 avail = Gui.AvailableSize;
            ResolveOrientation(avail);
            if (_sideBySide)
            {
                float maxBrowse = Math.Max(180.0f, avail.x - 240.0f);
                float browseWidth = Math.Clamp(_browseWidth, 180.0f, maxBrowse);
                using (Gui.Horizontal(0.0f))
                {
                    DrawBrowse(new Vector2(browseWidth, 0.0f));
                    if (Gui.SplitterVertical("##nav_split_v", ref browseWidth, 180.0f, maxBrowse))
                        _browseWidth = browseWidth;
                    using (Gui.Vertical())
                        DrawGrid();
                }
            }
            else
            {
                float maxGrid = Math.Max(120.0f, avail.y - 120.0f);
                float gridHeight = Math.Clamp(_gridHeight, 120.0f, maxGrid);
                DrawBrowse(new Vector2(0.0f, Math.Max(avail.y - gridHeight - 4.0f, 80.0f)));
                if (Gui.Splitter("##nav_split_h", ref gridHeight, 120.0f, maxGrid))
                    _gridHeight = gridHeight;
                DrawGrid();
            }

            DrawEditTagsModal();
            DrawTagModal();
        }

        private bool EnsureProject()
        {
            AssetDatabase? db = ProjectService.Assets;
            if (db is null)
                return false;
            if (_db != db)
            {
                if (_db is not null)
                    _db.Moved -= OnAssetMoved;
                _db = db;
                _db.Moved += OnAssetMoved;
                _index = db.Index;
                _tags = db.Tags;
                _bookmarks = db.Bookmarks;
                _seenIndexVersion = _index.Version;
                AssetThumbnails.Clear();
                _folder = AssetIndex.RootFolder;
                _history.Push(CurrentState());
                if (_pendingFolder is not null)
                {
                    NavigatorMode mode = _mode;
                    Navigate(_pendingFolder);
                    if (mode != NavigatorMode.Directory)
                        ApplyState(CurrentState() with { Mode = mode }, true);
                    _pendingFolder = null;
                }
            }
            return true;
        }

        private static readonly string? _expandHook = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_EXPAND");

        private void TickHooks()
        {
            if (_expandHook is not null && _expandedModels.Count == 0)
                foreach (string model in _expandHook.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    _expandedModels.Add(model);
            if (_contextHook is not null && _contextHookIn > 0 && --_contextHookIn == 0)
            {
                bool background = _contextHook is "empty" or "background";
                OpenContextMenu(background ? BackgroundMenu : ItemMenu, background ? _folder : _contextHook, 0, new Vector2(24.0f, 48.0f));
                _contextHook = null;
            }
            if (_openBookmarksIn > 0 && --_openBookmarksIn == 0)
                _openBookmarks = true;
            if (_typeTags is not null && _typeTagsIn > 0 && --_typeTagsIn == 0)
            {
                if (_mode != NavigatorMode.Tags)
                    ApplyState(CurrentState() with { Mode = NavigatorMode.Tags }, true);
                _tagInput.Type(_typeTags);
                _typeTags = null;
            }
        }

        private void ResolveOrientation(Vector2 avail)
        {
            bool side = avail.x >= avail.y * WideRatio && avail.x >= WideMinWidth;
            if (side == _sideBySide)
            {
                _candidateFrames = 0;
                return;
            }
            if (side != _candidateSide)
            {
                _candidateSide = side;
                _candidateFrames = 0;
            }
            if (++_candidateFrames >= 2)
            {
                _sideBySide = side;
                _candidateFrames = 0;
            }
        }

        // ------------------------------------------------------------
        // State and history
        // ------------------------------------------------------------
        private NavigatorState CurrentState() => new(_mode, _folder, _tagInput.Query.ToString(), _searchText.Text, _kinds);

        private void ApplyState(NavigatorState state, bool push)
        {
            _mode = state.Mode;
            if (_index is not null && _index.IsDirectory(state.Folder))
                _folder = AssetIndex.Normalize(state.Folder);
            if (_tagInput.Query.ToString() != state.Tags)
                _tagInput.SetQuery(state.Tags);
            if (_searchText.Text != state.Search)
                _searchText.Text = state.Search;
            _kinds = state.Kinds;
            _pathError = null;
            if (push)
                _history.Push(CurrentState());
        }

        private void Navigate(string folder)
        {
            string path = AssetIndex.Normalize(folder);
            if (_index is null || !_index.IsDirectory(path))
            {
                _pathError = $"No folder '{folder}'";
                return;
            }
            string parent = path;
            while (parent.Contains('/'))
            {
                parent = parent[..parent.LastIndexOf('/')];
                _expanded.Add(parent);
            }
            ApplyState(CurrentState() with { Mode = NavigatorMode.Directory, Folder = path }, true);
            _pathField.SetText(path, false);
        }

        private void PushKinds()
        {
            _history.Push(CurrentState());
        }

        // ------------------------------------------------------------
        // Results
        // ------------------------------------------------------------
        private void BuildResults()
        {
            _base.Clear();
            Array.Clear(_kindCounts);
            ParseGridSearch(out string nameQuery, out int tokenKinds);
            AssetIndex index = _index!;
            AssetTags tags = _tags!;

            IEnumerable<AssetEntry> source = _mode switch
            {
                NavigatorMode.Directory => index.Children(_folder),
                NavigatorMode.Tags => TagSource(index, tags),
                _ => SearchSource(index, tags),
            };
            foreach (AssetEntry entry in source)
            {
                if (nameQuery.Length > 0 && !entry.Name.Contains(nameQuery, StringComparison.OrdinalIgnoreCase))
                    continue;
                _base.Add(entry);
                if (!entry.IsFolder)
                    _kindCounts[(int)entry.Kind]++;
            }
            _base.Sort(CompareEntries);

            int kinds = _kinds | tokenKinds;
            _sections.Clear();
            Section folders = new("Folders", Icon.Folder, AssetIndex.IconColorOf(AssetKind.Folder));
            if (_mode == NavigatorMode.Directory && _folder.Contains('/') && nameQuery.Length == 0)
                folders.Items.Add(new GridItem(null, true));
            Dictionary<AssetKind, Section> byKind = new();
            Section files = new("Files", Icon.File, Style.Color(StyleColor.Icon));
            foreach (AssetEntry entry in _base)
            {
                if (entry.IsFolder)
                {
                    if (kinds == 0)
                        folders.Items.Add(new GridItem(entry, false));
                    continue;
                }
                if (kinds != 0 && (kinds & (1 << (int)entry.Kind)) == 0)
                    continue;
                if (_sort == SortMode.Type)
                {
                    if (!byKind.TryGetValue(entry.Kind, out Section section))
                        byKind[entry.Kind] = section = new Section(AssetIndex.PluralName(entry.Kind), AssetIndex.IconOf(entry.Kind), AssetIndex.IconColorOf(entry.Kind));
                    AddWithItems(section.Items, entry);
                }
                else
                {
                    AddWithItems(files.Items, entry);
                }
            }
            if (folders.Items.Count > 0)
                _sections.Add(folders);
            if (_sort == SortMode.Type)
            {
                foreach (AssetKind kind in Enum.GetValues<AssetKind>())
                    if (byKind.TryGetValue(kind, out Section section))
                        _sections.Add(section);
            }
            else if (files.Items.Count > 0)
            {
                _sections.Add(files);
            }
        }

        private int CompareEntries(AssetEntry a, AssetEntry b)
        {
            if (a.IsFolder != b.IsFolder)
                return a.IsFolder ? -1 : 1;
            int byName = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            int result = _sortColumn switch
            {
                DetailColumn.Type => string.Compare(TypeLabel(a), TypeLabel(b), StringComparison.OrdinalIgnoreCase),
                DetailColumn.Size => a.Size.CompareTo(b.Size),
                DetailColumn.Modified => a.Modified.CompareTo(b.Modified),
                _ => byName,
            };
            if (result == 0)
                result = byName;
            return _sortDescending ? -result : result;
        }

        private static string TypeLabel(AssetEntry entry) => AssetIndex.LabelOf(entry.Kind);

        private static string SizeLabel(AssetEntry entry)
        {
            if (entry.IsFolder)
                return "-";
            long size = entry.Size;
            if (size < 1024)
                return $"{size} B";
            if (size < 1024 * 1024)
                return $"{size / 1024.0:0.#} KB";
            return $"{size / (1024.0 * 1024.0):0.#} MB";
        }

        private IEnumerable<AssetEntry> TagSource(AssetIndex index, AssetTags tags)
        {
            TagQuery query = _tagInput.Query;
            if (query.IsEmpty)
                return Enumerable.Empty<AssetEntry>();
            HashSet<string>? paths = query.MatchingPaths(tags);
            IEnumerable<AssetEntry> assets = paths is null
                ? index.Entries.Where(e => !e.IsFolder && query.Matches(e, tags))
                : paths.Select(index.Find).OfType<AssetEntry>();
            if (query.Chips.Any(c => c.IsAttribute))
                return assets;
            HashSet<string> listed = new(StringComparer.OrdinalIgnoreCase);
            List<AssetEntry> result = new();
            foreach (AssetEntry entry in assets)
                if (listed.Add(entry.RelPath))
                    result.Add(entry);
            foreach (TagChip chip in query.Chips)
                foreach ((string path, string item) in tags.ItemsWithTag(chip.Tag))
                    if (!listed.Contains(path) && index.Find(path) is AssetEntry model && ItemMatches(query, tags.GetItem(path, item)) && listed.Add(path))
                        result.Add(model);
            return result;
        }

        private IEnumerable<AssetEntry> SearchSource(AssetIndex index, AssetTags tags)
        {
            string text = _searchText.Text.Trim();
            bool anyFilter = _filterBookmarked || _filterRecent || _filterUntagged;
            if (text.Length == 0 && !anyFilter)
                yield break;
            DateTime recent = DateTime.Now.AddDays(-7);
            foreach (AssetEntry entry in index.Entries)
            {
                if (text.Length > 0 && !entry.RelPath.Contains(text, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (_filterBookmarked && !_bookmarks!.IsBookmarked(entry.RelPath))
                    continue;
                if (_filterRecent && (entry.IsFolder || entry.Modified < recent))
                    continue;
                if (_filterUntagged && (entry.IsFolder || !tags.IsUntagged(entry.RelPath)))
                    continue;
                yield return entry;
            }
        }

        private void ParseGridSearch(out string nameQuery, out int tokenKinds)
        {
            tokenKinds = 0;
            List<string> words = new();
            foreach (string word in _gridSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.StartsWith("t:", StringComparison.OrdinalIgnoreCase) && TryParseKind(word[2..], out AssetKind kind))
                    tokenKinds |= 1 << (int)kind;
                else
                    words.Add(word);
            }
            nameQuery = string.Join(' ', words);
        }

        private static bool TryParseKind(string name, out AssetKind kind)
        {
            switch (name.ToLowerInvariant())
            {
                case "images": case "texture": case "textures": case "img": kind = AssetKind.Image; return true;
                case "scripts": case "cs": kind = AssetKind.Script; return true;
                case "meshes": case "model": case "models": kind = AssetKind.Mesh; return true;
                case "mat": case "materials": case "xcm": kind = AssetKind.Material; return true;
                case "archetype": case "archetypes": case "objects": case "xco": kind = AssetKind.Archetype; return true;
                case "prefabs": case "xcf": kind = AssetKind.Prefab; return true;
                case "pipeline": case "pipelines": case "xgp": kind = AssetKind.Pipeline; return true;
                case "rendertextures": case "rt": case "xcr": kind = AssetKind.RenderTexture; return true;
                case "moods": case "profile": case "profiles": case "xcl": kind = AssetKind.Mood; return true;
                case "physics": case "physicsmaterials": case "xcy": kind = AssetKind.PhysicsMaterial; return true;
                case "navigation": case "navmesh": case "navmeshes": case "xcn": kind = AssetKind.Navmesh; return true;
                case "controls": case "controlprofile": case "controlprofiles": case "xck": kind = AssetKind.ControlProfile; return true;
                case "ui": case "uidocument": case "uidocuments": case "xui": kind = AssetKind.UIDocument; return true;
                case "uitheme": case "uithemes": case "xuw": kind = AssetKind.UITheme; return true;
                case "font": case "fonts": case "ttf": kind = AssetKind.Font; return true;
                case "choreo": case "choreographs": case "graph": case "graphs": case "xgg": kind = AssetKind.ChoreoGraph; return true;
                case "dispatch": case "dispatchgraphs": case "xgx": kind = AssetKind.DispatchGraph; return true;
                case "steps": case "xgo": kind = AssetKind.Step; return true;
                case "shaders": case "hlsl": kind = AssetKind.Shader; return true;
                case "sound": case "sounds": kind = AssetKind.Audio; return true;
                case "scenes": kind = AssetKind.Scene; return true;
                case "txt": kind = AssetKind.Text; return true;
                case "md": case "markdown": case "docs": kind = AssetKind.Document; return true;
            }
            return AssetTags.TryParseType(name, out kind);
        }

        private int MatchCount()
        {
            int count = 0;
            foreach (Section section in _sections)
                foreach (GridItem item in section.Items)
                    if (item.Entry is { IsFolder: false } && !item.IsItem)
                        count++;
            return count;
        }

        // ------------------------------------------------------------
        // Browse section
        // ------------------------------------------------------------
        private void DrawBrowse(Vector2 size)
        {
            using var area = Gui.ScrollArea("##nav_browse", size);
            if (!area.IsOpen)
                return;

            Rect bookmarkButton = DrawBrowseToolbar();
            switch (_mode)
            {
                case NavigatorMode.Directory:
                    DrawDirectoryMode();
                    break;
                case NavigatorMode.Tags:
                    DrawTagsMode();
                    break;
                default:
                    DrawSearchMode();
                    break;
            }
            DrawBookmarksPopup(bookmarkButton);
        }

        private Rect DrawBrowseToolbar()
        {
            Rect bookmarkButton = default;
            using (Gui.Toolbar())
            {
                float navWidth = SegmentWidth(4);
                using (var canvas = Gui.Canvas("##nav_buttons", new Vector2(navWidth, SegHeight)))
                {
                    Painter draw = canvas.Draw;
                    Rect[] cells = SegmentCells(draw, 4);
                    if (SegGlyph(draw, "##back", cells[0], "Back", false, _history.CanBack, DrawLeftArrow).Clicked() && _history.Back() is NavigatorState back)
                        ApplyState(back, false);
                    if (SegGlyph(draw, "##forward", cells[1], "Forward", false, _history.CanForward, DrawRightArrow).Clicked() && _history.Forward() is NavigatorState forward)
                        ApplyState(forward, false);
                    if (SegGlyph(draw, "##refresh", cells[2], "Refresh", false, true, DrawRefresh).Clicked())
                    {
                        _db!.Refresh();
                        AssetThumbnails.Clear();
                    }
                    if (SegIcon(draw, "##bookmarks", cells[3], Icon.Star, "Bookmarks", false, true).Clicked())
                        _openBookmarks = true;
                    bookmarkButton = Offset(cells[3], canvas.Bounds.min);
                }
                Gui.FlexibleSpace();
                using (var canvas = Gui.Canvas("##nav_modes", new Vector2(SegmentWidth(3), SegHeight)))
                {
                    Painter draw = canvas.Draw;
                    Rect[] cells = SegmentCells(draw, 3);
                    NavigatorMode[] modes = { NavigatorMode.Directory, NavigatorMode.Tags, NavigatorMode.Search };
                    Icon[] icons = { Icon.Folder, Icon.Tag, Icon.Search };
                    string[] tips = { "Browse by directory", "Filter by tags", "Search by name" };
                    for (int i = 0; i < 3; i++)
                        if (SegIcon(draw, "##mode" + i, cells[i], icons[i], tips[i], _mode == modes[i], true).Clicked() && _mode != modes[i])
                            ApplyState(CurrentState() with { Mode = modes[i] }, true);
                }
            }
            return bookmarkButton;
        }

        private void DrawDirectoryMode()
        {
            if (!_pathField.Active && _pathField.Text.Text != _folder && !_pathField.IsOpen)
                _pathField.SetText(_folder, false);
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                Gui.Space(EditorStyle.BarEdge);
                AutoCompleteEvent ev = _pathField.OnGUI("Folder path", 0.0f, out string value);
                if (ev == AutoCompleteEvent.Commit)
                    Navigate(value);
                using (var canvas = Gui.Canvas("##nav_path_buttons", new Vector2(SegButton * 2.0f + 2.0f, SegHeight)))
                {
                    Painter draw = canvas.Draw;
                    Rect history = Rect.FromXYWH(0.0f, 0.0f, SegButton, SegHeight);
                    Rect go = Rect.FromXYWH(SegButton + 2.0f, 0.0f, SegButton, SegHeight);
                    if (SegGlyph(draw, "##recent", history, "Recent folders", false, _history.RecentFolders.Count > 0, DrawChevronDown).Clicked())
                        _pathField.ShowList(_history.RecentFolders.Select(f => new Suggestion(f, null, Icon.Folder, AssetIndex.IconColorOf(AssetKind.Folder))));
                    if (SegGlyph(draw, "##go", go, "Go to folder", false, true, DrawRightArrow).Clicked())
                        Navigate(_pathField.Text.Text);
                }
                Gui.Space(EditorStyle.BarEdge);
            }
            if (_pathError is not null)
            {
                using (Gui.Horizontal(EditorStyle.BarGap))
                {
                    Gui.Space(EditorStyle.BarEdge);
                    using var canvas = Gui.Canvas("##nav_path_error", new Vector2(0.0f, 18.0f));
                    canvas.Draw.Text(new Vector2(0.0f, 1.0f), new Color32(232, 96, 96, 255), _pathError);
                }
            }
            DrawTree();
        }

        private void DrawTree()
        {
            AssetIndex index = _index!;
            _treeRows.Clear();
            AddTreeRows(index, AssetIndex.RootFolder, AssetIndex.RootFolder, 0);
            if (index.HasKits)
                AddTreeRows(index, AssetIndex.KitsFolder, AssetIndex.KitsFolder, 0);

            _treeList.Count = _treeRows.Count;
            _treeList.RowHeight = RowHeight;
            _treeList.Flags = ListFlags.None;
            using ListScope list = Gui.List("##nav_tree", ref _treeList);
            if (!list.IsOpen)
                return;

            Color32 text = Style.Color(StyleColor.Text);
            Color32 textSelected = Style.Color(StyleColor.TextSelected);
            Color32 folderColor = AssetIndex.IconColorOf(AssetKind.Folder);
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            for (int i = _treeList.First; i < _treeList.Last && i < _treeRows.Count; i++)
            {
                TreeRow row = _treeRows[i];
                bool selected = _mode == NavigatorMode.Directory && string.Equals(row.Path, _folder, StringComparison.OrdinalIgnoreCase);
                bool expanded = _expanded.Contains(row.Path);
                TreeRowFlags flags = (row.HasChildren ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                    | (expanded ? TreeRowFlags.Expanded : TreeRowFlags.None)
                    | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);
                using TreeRowScope scope = Gui.TreeRow(i, row.Depth, flags);
                if (scope.Toggled || (scope.DoubleClicked && row.HasChildren))
                {
                    if (!_expanded.Remove(row.Path))
                        _expanded.Add(row.Path);
                }
                else if (scope.Clicked)
                {
                    Navigate(row.Path);
                }
                Painter draw = scope.Draw;
                if (selected)
                    EditorStyle.SelectionBar(draw, -(TreeArrowOffset + row.Depth * TreeIndent), RowHeight);
                Kit? kitRoot = index.HasKits ? KitRootOf(index, row.Path) : null;
                if (kitRoot is not null)
                    KitGui.KitIcon(draw, kitRoot, new Vector2(7.0f, RowHeight * 0.5f), 13.0f, kitRoot.State == KitState.Error ? KitGui.ErrorColor : null);
                else if (row.Depth == 0 && row.Path == AssetIndex.KitsFolder)
                    draw.Icon(Icon.Puzzle, new Vector2(7.0f, RowHeight * 0.5f), 13.0f, KitGui.FolderColor);
                else
                    draw.Icon(Icon.Folder, new Vector2(7.0f, RowHeight * 0.5f), 13.0f, folderColor);
                draw.Text(new Vector2(18.0f, textY), selected ? textSelected : text, row.Name);
                float chipX = 24.0f + Gui.MeasureText(row.Name).x;
                if (kitRoot is not null)
                {
                    chipX += KitGui.Chip(draw, KitGui.SourceTag(kitRoot.Entry.Type), chipX, RowHeight * 0.5f, false, KitGui.SourceColor(kitRoot.Entry.Type)) + 4.0f;
                    float pillsWidth = kitRoot.Platform == KitPlatform.Both ? 33.0f : 15.0f;
                    KitGui.Pills(draw, kitRoot.Platform, chipX + pillsWidth, RowHeight * 0.5f);
                    chipX += pillsWidth + 4.0f;
                    if (kitRoot.State == KitState.Error)
                        draw.Icon(Icon.Error, new Vector2(chipX + 6.0f, RowHeight * 0.5f), 11.0f, KitGui.ErrorColor);
                    else if (kitRoot.IsDll)
                        draw.Icon(Icon.Lock, new Vector2(chipX + 6.0f, RowHeight * 0.5f), 11.0f, Style.Color(StyleColor.TextDim));
                    if (scope.Interaction.Hovered())
                        Gui.Tooltip($"{kitRoot.Name} · {kitRoot.TypeLabel} kit · {KitGui.PlatformText(kitRoot.Platform)} · {kitRoot.StateText}{(kitRoot.IsDll ? " · Read-only" : string.Empty)}");
                }
                else if (index.HasKits && AssemblyRootOf(row.Path) is KitAssemblyInfo assemblyRoot)
                {
                    draw.CircleFilled(new Vector2(11.0f, RowHeight * 0.5f + 3.0f), 4.5f, new Color32(30, 30, 30, 255));
                    draw.Icon(Icon.Puzzle, new Vector2(11.0f, RowHeight * 0.5f + 3.0f), 6.5f, assemblyRoot.Assembly.IsEditor ? KitGui.EditorColor : KitGui.RuntimeColor);
                    KitGui.Pill(draw, assemblyRoot.Assembly.IsEditor ? KitPlatform.Editor : KitPlatform.Runtime, chipX + 15.0f, RowHeight * 0.5f);
                    if (scope.Interaction.Hovered())
                        Gui.Tooltip($"{assemblyRoot.Assembly.Name}.xgk · {(assemblyRoot.Assembly.IsEditor ? "Editor" : "Runtime")} assembly");
                }
                else if (AssetScope.IsEditorOnly(row.Path, true) && AssetScope.IsEditorFolderName(row.Name))
                    DrawEditorChip(draw, new Vector2(chipX, MathF.Round((RowHeight - EditorChipSize) * 0.5f)));
            }
        }

        private const float EditorChipSize = 14.0f;

        private static Kit? KitRootOf(AssetIndex index, string path) =>
            index.Roots.FirstOrDefault(r => string.Equals(r.RelPath, path, StringComparison.OrdinalIgnoreCase)) is AssetRoot root ? KitService.Find(root.Kit) : null;

        private static KitAssemblyInfo? AssemblyRootOf(string path) =>
            KitService.KitOf(path) is Kit kit && !string.Equals(kit.RelRoot, path, StringComparison.OrdinalIgnoreCase)
                ? kit.Assemblies.FirstOrDefault(a => string.Equals(a.IncludeRel, path, StringComparison.OrdinalIgnoreCase)) : null;

        private static bool IsEditorAssemblyRoot(string path) =>
            KitService.KitOf(path) is Kit kit && kit.Assemblies.Any(a => a.Assembly.IsEditor && string.Equals(a.IncludeRel, path, StringComparison.OrdinalIgnoreCase));

        // The amber E on Editor folders and the assets in them: editor-only, so runtime assets can't reference them.
        private static void DrawEditorChip(Painter draw, Vector2 position)
        {
            Rect rect = Rect.FromXYWH(position.x, position.y, EditorChipSize, EditorChipSize);
            draw.RectFilled(rect, AssetDrillPopup.EditorColor, 3.0f);
            Vector2 size = Gui.MeasureText("E");
            draw.Text(new Vector2(MathF.Round(rect.Center.x - size.x * 0.5f), MathF.Round(rect.Center.y - size.y * 0.5f)), new Color32(30, 22, 8, 255), "E");
        }

        private void AddTreeRows(AssetIndex index, string path, string name, int depth)
        {
            bool hasChildren = index.HasSubfolders(path);
            _treeRows.Add(new TreeRow(path, name, depth, hasChildren));
            if (!hasChildren || !_expanded.Contains(path))
                return;
            foreach (AssetEntry child in index.Children(path))
                if (child.IsFolder)
                    AddTreeRows(index, child.RelPath, child.Name, depth + 1);
        }

        private void DrawTagsMode()
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                Gui.Space(EditorStyle.BarEdge);
                using (Gui.Vertical())
                {
                    using (var card = Gui.Card("##nav_tag_card", "Filter by tags", Icon.Tag, null, Style.Color(StyleColor.IconComponent)))
                    {
                        if (card.IsOpen)
                        {
                            string summary = $"{MatchCount()} of {_index!.Entries.Count(e => !e.IsFolder)} files";
                            if (_tagInput.OnGUI(_tags!, _index, summary))
                                _history.Push(CurrentState());
                        }
                    }
                    if (Gui.Button("Show all tags"))
                        _openAllTags = true;
                    DrawAllTagsPopup();
                }
                Gui.Space(EditorStyle.BarEdge);
            }
        }

        private void DrawAllTagsPopup()
        {
            Rect anchor = Gui.ItemRect;
            if (_openAllTags)
            {
                _openAllTags = false;
                Gui.OpenPopup(AllTagsPopupId);
            }
            using var popup = Gui.Popup(AllTagsPopupId, new Vector2(anchor.min.x, anchor.max.y + 2.0f), new Vector2(240.0f, 0.0f));
            if (!popup.IsOpen)
                return;
            List<TagCount> all = _tags!.UserTags().Concat(_tags.AttributeTags(_index!)).ToList();
            float listHeight = Math.Min(all.Count * RowHeight + 4.0f, 320.0f);
            using var scroll = Gui.ScrollArea("##nav_all_tags_list", new Vector2(240.0f, listHeight));
            if (!scroll.IsOpen)
                return;
            using var canvas = Gui.Canvas("##nav_all_tags_rows", new Vector2(240.0f, all.Count * RowHeight + 4.0f));
            Painter draw = canvas.Draw;
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            for (int i = 0; i < all.Count; i++)
            {
                Rect row = Rect.FromXYWH(2.0f, 2.0f + i * RowHeight, 236.0f, RowHeight);
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##tag_row", row);
                if (hit.Hovered())
                    draw.RectFilled(row, Style.Color(StyleColor.Accent), 3.0f);
                bool user = !all[i].Tag.StartsWith('@');
                if (user)
                {
                    string description = _tags.Description(all[i].Tag);
                    Gui.Tooltip(description.Length > 0 ? description + "\nRight-click to rename, describe or delete" : "Right-click to rename, describe or delete");
                }
                Color32 text = hit.Hovered() ? Style.Color(StyleColor.TextOnAccent) : Style.Color(StyleColor.Text);
                Color32 iconColor = !hit.Hovered() && user && _tags.Color(all[i].Tag) is Color32 tint ? tint : text;
                draw.Icon(user ? Icon.Tag : Icon.File, new Vector2(row.min.x + 10.0f, row.min.y + RowHeight * 0.5f), 12.0f, iconColor);
                draw.Text(new Vector2(row.min.x + 22.0f, row.min.y + textY), text, all[i].Tag);
                string count = all[i].Count.ToString();
                draw.Text(new Vector2(row.max.x - Gui.MeasureText(count).x - 8.0f, row.min.y + textY), hit.Hovered() ? text : Style.Color(StyleColor.TextDim), count);
                if (hit.Clicked())
                {
                    _tagInput.AddChip(all[i].Tag, false);
                    _history.Push(CurrentState());
                    Gui.ClosePopup();
                }
                else if (user && (hit & Result.RightClicked) != 0)
                {
                    OpenTagModal(all[i].Tag);
                    Gui.ClosePopup();
                }
            }
        }

        private void DrawSearchMode()
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                Gui.Space(EditorStyle.BarEdge);
                using (Gui.Vertical())
                {
                    if (Gui.SearchField("##nav_search", _searchText, 0.0f))
                        _searchDirty = true;
                    if (_searchDirty && !Gui.ItemActive)
                    {
                        _searchDirty = false;
                        _history.Push(CurrentState());
                    }
                    using var card = Gui.Card("##nav_search_filters", "Search filter", Icon.Search, null, Style.Color(StyleColor.Icon));
                    if (card.IsOpen)
                    {
                        float width = Gui.AvailableSize.x;
                        using var canvas = Gui.Canvas("##nav_quick_filters", new Vector2(width, 3.0f * (SegHeight + 3.0f)));
                        Painter draw = canvas.Draw;
                        DrawQuickFilter(draw, 0, "Bookmarked", Icon.Star, Style.Color(StyleColor.IconWarning), ref _filterBookmarked, width);
                        DrawQuickFilter(draw, 1, "Recently changed", Icon.Step, Style.Color(StyleColor.IconComponent), ref _filterRecent, width);
                        DrawQuickFilter(draw, 2, "Untagged", Icon.Tag, Style.Color(StyleColor.TextDim), ref _filterUntagged, width);
                    }
                }
                Gui.Space(EditorStyle.BarEdge);
            }
        }

        private static void DrawQuickFilter(Painter draw, int index, string label, Icon icon, Color32 color, ref bool on, float width)
        {
            Rect rect = Rect.FromXYWH(0.0f, index * (SegHeight + 3.0f), width, SegHeight);
            if (ToggleButton.Draw(draw, "##quick" + index, rect, icon, color, label, null, null, on, true, ToggleDot.Check).Clicked())
                on = !on;
        }

        // ------------------------------------------------------------
        // Bookmarks
        // ------------------------------------------------------------
        private void DrawBookmarksPopup(Rect button)
        {
            const float width = 260.0f;
            if (_openBookmarks)
            {
                _openBookmarks = false;
                Gui.OpenPopup(BookmarksPopupId);
            }
            using var popup = Gui.Popup(BookmarksPopupId, new Vector2(button.min.x, button.max.y + 2.0f), new Vector2(width, 0.0f));
            if (!popup.IsOpen)
                return;
            Bookmarks bookmarks = _bookmarks!;
            string query = CurrentQuery();
            float inner = width - 8.0f;
            float height = 22.0f + 4.0f + SegHeight + 4.0f + SegHeight + 6.0f
                + 22.0f + Math.Max(bookmarks.Searches.Count, 1) * RowHeight + 4.0f
                + 22.0f + Math.Max(bookmarks.Items.Count, 1) * RowHeight + 6.0f + SegHeight + 6.0f;
            using var canvas = Gui.Canvas("##nav_bookmarks", new Vector2(width, height));
            Painter draw = canvas.Draw;
            float y = 0.0f;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, 22.0f), Style.Color(StyleColor.PanelHeaderBg), 4.0f);
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(8.0f, 4.0f), Style.Color(StyleColor.Text), "Bookmarks");
            y += 26.0f;
            float half = (inner - 4.0f) * 0.5f;
            if (ToggleButton.Draw(draw, "##add_search", Rect.FromXYWH(4.0f, y, half, SegHeight), Icon.Search, null, "Add Search", null,
                query.Length > 0 ? $"Save {NavigatorState.ModeName(_mode)}: {query}" : "Nothing to save", false, query.Length > 0, ToggleDot.None).Clicked())
                bookmarks.AddSearch(NavigatorState.ModeName(_mode), query);
            if (ToggleButton.Draw(draw, "##add_selection", Rect.FromXYWH(8.0f + half, y, half, SegHeight), Icon.Plus, null, "Add Selection", null,
                _selected ?? "Select an asset first", false, _selected is not null, ToggleDot.None).Clicked() && _selected is not null)
                bookmarks.AddItem(_selected);
            y += SegHeight + 4.0f;
            if (ToggleButton.Draw(draw, "##close_on_select", Rect.FromXYWH(4.0f, y, inner, SegHeight), Icon.None, null, "Close on Selection", null, null,
                bookmarks.CloseOnSelection, true, ToggleDot.Check).Clicked())
                bookmarks.CloseOnSelection = !bookmarks.CloseOnSelection;
            y += SegHeight + 6.0f;

            bool close = false;
            y = DrawBookmarkHeader(draw, "Saved searches", y, width);
            if (bookmarks.Searches.Count == 0)
                y = DrawEmptyRow(draw, "No saved searches", y);
            SavedSearch? removeSearch = null;
            for (int i = 0; i < bookmarks.Searches.Count; i++)
            {
                SavedSearch search = bookmarks.Searches[i];
                NavigatorMode mode = NavigatorState.ParseMode(search.Mode);
                Icon icon = mode == NavigatorMode.Tags ? Icon.Tag : mode == NavigatorMode.Search ? Icon.Search : Icon.Folder;
                int action = DrawBookmarkRow(draw, "##search" + i, icon, search.Query, y, width);
                if (action == 1)
                {
                    ApplySavedSearch(search);
                    close = bookmarks.CloseOnSelection;
                }
                else if (action == 2)
                    removeSearch = search;
                y += RowHeight;
            }
            y += 4.0f;
            y = DrawBookmarkHeader(draw, "Saved items", y, width);
            if (bookmarks.Items.Count == 0)
                y = DrawEmptyRow(draw, "No saved items", y);
            string? removeItem = null;
            for (int i = 0; i < bookmarks.Items.Count; i++)
            {
                string item = bookmarks.Items[i];
                AssetEntry? entry = _index!.Find(item);
                Icon icon = entry is null ? Icon.Warning : AssetIndex.IconOf(entry.Kind);
                int action = DrawBookmarkRow(draw, "##item" + i, icon, AssetNames.DisplayPath(item, entry?.IsFolder ?? false), y, width);
                if (action == 1)
                {
                    RevealItem(item);
                    close = bookmarks.CloseOnSelection;
                }
                else if (action == 2)
                    removeItem = item;
                y += RowHeight;
            }
            y += 6.0f;
            if (ToggleButton.Draw(draw, "##bookmarks_done", Rect.FromXYWH(4.0f, y, inner, SegHeight), Icon.None, null, "Done", null, null, false, true, ToggleDot.None).Clicked())
                close = true;
            if (removeSearch is not null)
                bookmarks.RemoveSearch(removeSearch);
            if (removeItem is not null)
                bookmarks.RemoveItem(removeItem);
            if (close)
                Gui.ClosePopup();
        }

        private static float DrawBookmarkHeader(Painter draw, string title, float y, float width)
        {
            draw.RectFilled(Rect.FromXYWH(0.0f, y, width, 22.0f), Style.Color(StyleColor.PanelHeaderBg));
            float w = Gui.MeasureText(title).x;
            draw.Text(new Vector2(MathF.Round((width - w) * 0.5f), y + 4.0f), Style.Color(StyleColor.Text), title);
            return y + 22.0f;
        }

        private static float DrawEmptyRow(Painter draw, string text, float y)
        {
            draw.Text(new Vector2(10.0f, y + 2.0f), Style.Color(StyleColor.TextDim), text);
            return y + RowHeight;
        }

        // 0 = nothing, 1 = row clicked, 2 = remove clicked.
        private static int DrawBookmarkRow(Painter draw, string id, Icon icon, string text, float y, float width)
        {
            Rect row = Rect.FromXYWH(2.0f, y, width - 4.0f, RowHeight);
            Result hit = Gui.HitArea(id, row);
            bool hovered = hit.Hovered();
            if (hovered)
                draw.RectFilled(row, Style.Color(StyleColor.Selection), 3.0f);
            draw.Icon(icon, new Vector2(row.min.x + 10.0f, y + RowHeight * 0.5f), 13.0f, Style.Color(StyleColor.Icon));
            float textY = MathF.Round(y + (RowHeight - Gui.MeasureText("A").y) * 0.5f);
            draw.PushClip(new Rect(new Vector2(row.min.x, y), new Vector2(row.max.x - 22.0f, y + RowHeight)));
            draw.Text(new Vector2(row.min.x + 22.0f, textY), Style.Color(StyleColor.Text), text);
            draw.PopClip();
            if (hovered || (hit & Result.Active) != 0)
            {
                Rect trash = Rect.FromXYWH(row.max.x - 20.0f, y + 2.0f, 16.0f, 16.0f);
                Result trashHit = Gui.HitArea(id + "_remove", trash);
                Gui.Tooltip("Remove Bookmark");
                draw.Icon(Icon.Trash, trash.Center, 12.0f, Style.Color(trashHit.Hovered() ? StyleColor.Text : StyleColor.TextDim));
                if (trashHit.Clicked())
                    return 2;
            }
            return hit.Clicked() ? 1 : 0;
        }

        private string CurrentQuery() => _mode switch
        {
            NavigatorMode.Directory => _folder,
            NavigatorMode.Tags => _tagInput.Query.ToString(),
            _ => _searchText.Text.Trim(),
        };

        private void ApplySavedSearch(SavedSearch search)
        {
            NavigatorMode mode = NavigatorState.ParseMode(search.Mode);
            switch (mode)
            {
                case NavigatorMode.Directory:
                    Navigate(search.Query);
                    break;
                case NavigatorMode.Tags:
                    _tagInput.SetQuery(search.Query);
                    ApplyState(CurrentState() with { Mode = NavigatorMode.Tags, Tags = _tagInput.Query.ToString() }, true);
                    break;
                default:
                    ApplyState(CurrentState() with { Mode = NavigatorMode.Search, Search = search.Query }, true);
                    break;
            }
        }

        // Shows the item's folder and highlights it (folders open themselves).
        public void Reveal(string relPath) => RevealItem(relPath);

        private void RevealItem(string relPath)
        {
            AssetEntry? entry = _index!.Find(relPath);
            if (entry is null)
                return;
            Navigate(entry.IsFolder ? entry.RelPath : entry.Parent);
            _selected = entry.RelPath;
        }

        // ------------------------------------------------------------
        // Grid section
        // ------------------------------------------------------------
        private void DrawGrid()
        {
            DrawBreadcrumb();
            DrawGridToolbar();
            if (_option != OptionTab.None)
                DrawOptionRow();
            DrawResults();
        }

        private void DrawBreadcrumb()
        {
            using var canvas = Gui.Canvas("##nav_breadcrumb", new Vector2(0.0f, 22.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(new Rect(new Vector2(0.0f, 0.0f), canvas.Size), Style.Color(StyleColor.TopBarBg));
            float textY = MathF.Round((22.0f - Gui.MeasureText("A").y) * 0.5f);
            Color32 text = Style.Color(StyleColor.Text);
            Color32 dim = Style.Color(StyleColor.TextDim);
            if (_mode != NavigatorMode.Directory)
            {
                string title = _mode == NavigatorMode.Tags ? "Tag results" : "Search results";
                draw.Text(new Vector2(8.0f, textY), text, title);
                draw.Text(new Vector2(14.0f + Gui.MeasureText(title).x, textY), dim, $"· {MatchCount()} files");
                return;
            }
            string[] parts = _folder.Split('/');
            float x = 8.0f;
            for (int i = 0; i < parts.Length; i++)
            {
                float w = Gui.MeasureText(parts[i]).x;
                Rect segment = Rect.FromXYWH(x - 3.0f, 2.0f, w + 6.0f, 18.0f);
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##crumb", segment);
                bool last = i == parts.Length - 1;
                if (hit.Hovered() && !last)
                    draw.RectFilled(segment, Style.Color(StyleColor.PanelHeaderHover), 3.0f);
                draw.Text(new Vector2(x, textY), last ? text : dim, parts[i]);
                if (hit.Clicked() && !last)
                    Navigate(string.Join('/', parts, 0, i + 1));
                x += w + 6.0f;
                if (!last)
                {
                    DrawChevronRight(draw, new Vector2(x + 3.0f, 11.0f), dim);
                    x += 12.0f;
                }
            }
            if (_index?.RootOf(_folder) is AssetRoot kitRoot)
            {
                KitType type = KitService.Find(kitRoot.Kit)?.Entry.Type ?? (kitRoot.ReadOnly ? KitType.Dll : KitType.Folder);
                float w = KitGui.Chip(draw, type == KitType.Dll ? "DLL Kit" : type == KitType.Git ? "Git Kit" : "Folder Kit", x + 6.0f, 11.0f, false, KitGui.SourceColor(type));
                if (kitRoot.ReadOnly)
                {
                    draw.Icon(Icon.Lock, new Vector2(x + 16.0f + w, 11.0f), 11.0f, dim);
                    draw.Text(new Vector2(x + 24.0f + w, textY), dim, "Read-only");
                }
            }
        }

        private void DrawGridToolbar()
        {
            using (Gui.Toolbar())
            {
                using (var canvas = Gui.Canvas("##nav_options", new Vector2(SegmentWidth(4), SegHeight)))
                {
                    Painter draw = canvas.Draw;
                    Rect[] cells = SegmentCells(draw, 4);
                    int tokenKinds;
                    ParseGridSearch(out _, out tokenKinds);
                    bool filtered = (_kinds | tokenKinds) != 0;
                    if (SegIcon(draw, "##opt_hide", cells[0], Icon.EyeOff, "Hide options", _option == OptionTab.None, true).Clicked())
                        _option = OptionTab.None;
                    if (SegIcon(draw, "##opt_view", cells[1], Icon.View, "View", _option == OptionTab.View, true).Clicked())
                        _option = _option == OptionTab.View ? OptionTab.None : OptionTab.View;
                    if (SegIcon(draw, "##opt_filter", cells[2], Icon.Filter, filtered ? "Filter (active)" : "Filter", _option == OptionTab.Filter, true,
                        filtered ? ToggleDot.Accent : ToggleDot.None).Clicked())
                        _option = _option == OptionTab.Filter ? OptionTab.None : OptionTab.Filter;
                    if (SegIcon(draw, "##opt_sort", cells[3], Icon.Sort, "Sorting", _option == OptionTab.Sort, true).Clicked())
                        _option = _option == OptionTab.Sort ? OptionTab.None : OptionTab.Sort;
                }
                Gui.SearchField("##nav_grid_search", _gridSearch, 0.0f);
                Gui.Tooltip("Filter by name; t:image, t:script, ... filter by type");
                if (Gui.Button("Clear"))
                {
                    _gridSearch.Text = string.Empty;
                    _kinds = 0;
                    if (_mode == NavigatorMode.Tags && !_tagInput.Query.IsEmpty)
                        _tagInput.SetQuery(string.Empty);
                    if (_mode == NavigatorMode.Search)
                        _searchText.Text = string.Empty;
                    _history.Push(CurrentState());
                }
            }
        }

        private void DrawOptionRow()
        {
            using (Gui.Horizontal(0.0f))
            {
                Gui.Space(EditorStyle.BarPadding);
                switch (_option)
                {
                    case OptionTab.View:
                        DrawViewRow();
                        break;
                    case OptionTab.Filter:
                        DrawFilterRow();
                        break;
                    case OptionTab.Sort:
                        DrawSortRow();
                        break;
                }
                Gui.Space(EditorStyle.BarPadding);
            }
        }

        private void DrawViewRow()
        {
            using var canvas = Gui.Canvas("##nav_view_row", new Vector2(0.0f, OptionRowHeight));
            Painter draw = canvas.Draw;
            string[] labels = { "Details", "Small", "Medium", "Large" };
            Icon[] icons = { Icon.Console, Icon.View, Icon.View, Icon.View };
            float width = Math.Min((canvas.Size.x - 3.0f * 2.0f) / 4.0f, 110.0f);
            for (int i = 0; i < 4; i++)
            {
                Rect rect = Rect.FromXYWH(i * (width + 2.0f), 2.0f, width, SegHeight);
                if (ToggleButton.Draw(draw, "##view" + i, rect, icons[i], null, labels[i], null, null, (int)_view == i, true, ToggleDot.Radio).Clicked())
                    _view = (ViewSize)i;
            }
        }

        private void DrawSortRow()
        {
            using var canvas = Gui.Canvas("##nav_sort_row", new Vector2(0.0f, OptionRowHeight));
            Painter draw = canvas.Draw;
            string[] labels = { "No sorting", "By type", "By status", "By user" };
            Icon[] icons = { Icon.Console, Icon.Cards, Icon.Info, Icon.Account };
            float width = (canvas.Size.x - 3.0f * 2.0f) / 4.0f;
            for (int i = 0; i < 4; i++)
            {
                bool enabled = i < 2;
                Rect rect = Rect.FromXYWH(i * (width + 2.0f), 2.0f, width, SegHeight);
                bool on = (int)_sort == i;
                Result hit = ToggleButton.Draw(draw, "##sort" + i, rect, icons[i], null, labels[i], null, enabled ? null : "Not available yet", on, enabled, ToggleDot.None);
                if (hit.Clicked())
                    _sort = (SortMode)i;
            }
        }

        private void DrawFilterRow()
        {
            ParseGridSearch(out _, out int tokenKinds);
            int kinds = _kinds | tokenKinds;
            int filesTotal = 0;
            foreach (AssetKind kind in _filterKinds)
                filesTotal += _kindCounts[(int)kind];

            using var canvas = Gui.Canvas("##nav_filter_row", new Vector2(0.0f, OptionRowHeight));
            Painter draw = canvas.Draw;
            float available = canvas.Size.x;
            int count = _filterKinds.Length + 1;
            string[] labels = new string[count];
            string[] badges = new string[count];
            labels[0] = "All";
            badges[0] = filesTotal.ToString();
            for (int i = 0; i < _filterKinds.Length; i++)
            {
                labels[i + 1] = AssetIndex.PluralName(_filterKinds[i]);
                badges[i + 1] = _kindCounts[(int)_filterKinds[i]].ToString();
            }

            bool iconOnly = false;
            float total = 0.0f;
            for (int i = 0; i < count; i++)
                total += ToggleButton.Measure(labels[i], badges[i], false) + 2.0f;
            if (total > available)
                iconOnly = true;
            float iconWidth = ToggleButton.Measure(null, null, true) + 4.0f;
            float moreWidth = 34.0f;
            int visible = count;
            if (iconOnly && count * (iconWidth + 2.0f) > available)
                visible = Math.Max(1, (int)((available - moreWidth - 2.0f) / (iconWidth + 2.0f)));

            float x = 0.0f;
            for (int i = 0; i < visible; i++)
            {
                float w = iconOnly ? iconWidth : ToggleButton.Measure(labels[i], badges[i], false);
                Rect rect = Rect.FromXYWH(x, 2.0f, w, SegHeight);
                DrawKindToggle(draw, i, rect, kinds, iconOnly, labels[i], badges[i]);
                x += w + 2.0f;
            }
            if (visible < count)
            {
                Rect more = Rect.FromXYWH(x, 2.0f, moreWidth, SegHeight);
                int hidden = count - visible;
                bool anyHiddenOn = false;
                for (int i = visible; i < count; i++)
                    anyHiddenOn |= i > 0 && (kinds & (1 << (int)_filterKinds[i - 1])) != 0;
                Result hit = Gui.HitArea("##kind_more", more);
                Gui.Tooltip($"{hidden} more types");
                ToggleButton.Background(draw, more, false, true, hit.Hovered(), (hit & Result.Active) != 0);
                string text = "+" + hidden;
                Vector2 size = Gui.MeasureText(text);
                draw.Text(new Vector2(MathF.Round(more.Center.x - size.x * 0.5f), MathF.Round(more.Center.y - size.y * 0.5f)), Style.Color(StyleColor.Text), text);
                ToggleButton.Dot(draw, more, anyHiddenOn ? ToggleDot.Accent : ToggleDot.None, false, true);
                if (hit.Clicked())
                    _openKindMore = true;
                _kindMoreRect = Offset(more, canvas.Bounds.min);
            }
            DrawKindMorePopup(visible, count, kinds, labels, badges);
        }

        private void DrawKindToggle(Painter draw, int index, Rect rect, int kinds, bool iconOnly, string label, string badge)
        {
            bool on;
            Icon icon;
            Color32? color;
            if (index == 0)
            {
                on = kinds == 0;
                icon = Icon.Cards;
                color = null;
            }
            else
            {
                AssetKind kind = _filterKinds[index - 1];
                on = (kinds & (1 << (int)kind)) != 0;
                icon = AssetIndex.IconOf(kind);
                color = AssetIndex.IconColorOf(kind);
            }
            string tip = $"{label} ({badge})";
            Result hit = ToggleButton.Draw(draw, "##kind" + index, rect, icon, color, iconOnly ? null : label, iconOnly ? null : badge, tip, on, true, ToggleDot.Check);
            if (hit.Clicked())
                ToggleKind(index);
        }

        private void ToggleKind(int index)
        {
            if (index == 0)
                _kinds = 0;
            else
                _kinds ^= 1 << (int)_filterKinds[index - 1];
            PushKinds();
        }

        private void DrawKindMorePopup(int visible, int count, int kinds, string[] labels, string[] badges)
        {
            if (_openKindMore)
            {
                _openKindMore = false;
                Gui.OpenPopup(KindMorePopupId);
            }
            const float width = 180.0f;
            Vector2 position = new(Math.Max(_kindMoreRect.max.x - width, 0.0f), _kindMoreRect.max.y + 2.0f);
            using var popup = Gui.Popup(KindMorePopupId, position, new Vector2(width, 0.0f));
            if (!popup.IsOpen)
                return;
            int rows = count - visible;
            using var canvas = Gui.Canvas("##nav_kind_more_rows", new Vector2(width, rows * (SegHeight + 2.0f) + 6.0f));
            Painter draw = canvas.Draw;
            for (int i = visible; i < count; i++)
            {
                Rect rect = Rect.FromXYWH(4.0f, 4.0f + (i - visible) * (SegHeight + 2.0f), width - 8.0f, SegHeight);
                DrawKindToggle(draw, i, rect, kinds, false, labels[i], badges[i]);
            }
        }

        private void DrawResults()
        {
            using var area = Gui.ScrollArea("##nav_results", new Vector2(0.0f, 0.0f), ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            if (_sections.Count == 0)
            {
                string message = _mode switch
                {
                    NavigatorMode.Tags when _tagInput.Query.IsEmpty => "Add tags to find assets.",
                    NavigatorMode.Search when _searchText.Text.Trim().Length == 0 && !_filterBookmarked && !_filterRecent && !_filterUntagged => "Type a name or pick a filter to search.",
                    _ => "No matching assets.",
                };
                using (var canvas = Gui.Canvas("##nav_empty", new Vector2(0.0f, Math.Max(24.0f, MathF.Floor(Gui.AvailableSize.y) - 1.0f))))
                {
                    canvas.Draw.Text(new Vector2(4.0f, 4.0f), Style.Color(StyleColor.TextDim), message);
                    if ((Gui.HitArea("##nav_empty_area", Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, canvas.Size.y)) & Result.RightClicked) != 0)
                        OpenContextMenu(BackgroundMenu, _folder, 0);
                }
                DrawContextPopup(0);
                return;
            }
            if (_view == ViewSize.Details)
            {
                DrawDetails();
                DrawContextPopup(0);
                return;
            }
            for (int s = 0; s < _sections.Count; s++)
            {
                using (Gui.Id(s))
                {
                    DrawTileSection(_sections[s], s, s == _sections.Count - 1);
                    DrawContextPopup(s);
                }
                if (s < _sections.Count - 1)
                    Gui.Space(6.0f);
            }
        }

        private static string SectionLabel(Section section) => $"{section.Title} ({section.Items.Count(i => !i.Up && !i.IsItem)})";

        private void DrawSectionBar(Painter draw, Rect bar, string label)
        {
            using (Gui.Font(FontStyle.Bold))
            {
                float labelWidth = Gui.MeasureText(label).x;
                float textY = MathF.Round((bar.Height - Gui.MeasureText("A").y) * 0.5f);
                draw.Text(new Vector2(MathF.Round(bar.Center.x - labelWidth * 0.5f), bar.min.y + textY), Style.Color(StyleColor.Text), label);
            }
        }

        private (float Tile, float Icon) TileSize() => _view switch
        {
            ViewSize.Small => (60.0f, 26.0f),
            ViewSize.Large => (112.0f, 64.0f),
            _ => (80.0f, 40.0f),
        };

        private void DrawTileSection(Section section, int sectionIndex, bool last)
        {
            const float barHeight = 22.0f;
            const float pad = 8.0f;
            (float tile, float iconSize) = TileSize();
            float lineHeight = Gui.MeasureText("A").y;
            float tileHeight = tile + lineHeight * 2.0f - 10.0f;
            float width = Gui.AvailableSize.x;
            float inner = width - pad * 2.0f;
            int columns = Math.Max(1, (int)((inner + TileGap) / (tile + TileGap)));
            int rows = (section.Items.Count + columns - 1) / columns;
            float height = barHeight + pad * 2.0f + Math.Max(0.0f, rows * (tileHeight + TileGap) - TileGap);
            if (last)
                height = Math.Max(height, MathF.Floor(Gui.AvailableSize.y) - 1.0f);
            using var canvas = Gui.Canvas("##nav_tiles", new Vector2(width, height));
            Painter draw = canvas.Draw;
            Rect frame = Rect.FromXYWH(0.0f, 0.0f, width, height);
            draw.RectFilled(frame, Style.Color(StyleColor.HeaderBg), 4.0f);
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, barHeight), _sectionBg, 4.0f);
            draw.RectFilled(Rect.FromXYWH(0.0f, barHeight * 0.5f, width, barHeight * 0.5f), _sectionBg);
            DrawSectionBar(draw, Rect.FromXYWH(0.0f, 0.0f, width, barHeight), SectionLabel(section));
            draw.Rect(frame, Style.Color(StyleColor.Border), 4.0f);
            if ((Gui.HitArea("##tiles_background", frame) & Result.RightClicked) != 0)
                OpenContextMenu(BackgroundMenu, _folder, sectionIndex);
            for (int i = 0; i < section.Items.Count; i++)
            {
                GridItem item = section.Items[i];
                Rect rect = Rect.FromXYWH(pad + (i % columns) * (tile + TileGap), barHeight + pad + (i / columns) * (tileHeight + TileGap), tile, tileHeight);
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##tile", rect);
                string name = item.Up ? ".." : item.IsItem ? ItemLabel(item.Item!) : item.Entry!.DisplayName;
                Gui.Tooltip(item.Up ? "Up one folder" : item.IsItem ? $"{ItemLabel(item.Item!)}\n{ItemKindLabel(item.Item!)} from {item.Entry!.DisplayName}"
                    : $"{AssetNames.DisplayPath(item.Entry!.RelPath, item.Entry.IsFolder)}\n{AssetIndex.LabelOf(item.Entry.Kind)}"
                        + (AssetScope.IsEditorOnly(item.Entry.RelPath, item.Entry.IsFolder) ? " (editor-only)" : string.Empty));
                bool selected = !item.Up && string.Equals(_selected, item.Key, StringComparison.OrdinalIgnoreCase);
                if (item.IsItem)
                    draw.RectFilled(rect, new Color32(90, 140, 200, 22), 4.0f);
                if (selected)
                {
                    draw.RectFilled(rect, Style.Color(StyleColor.Selection), 4.0f);
                    draw.RectFilled(Rect.FromXYWH(rect.min.x, rect.min.y, EditorStyle.SelectionBarWidth, rect.Height), Style.Color(StyleColor.Accent));
                }
                else if (hit.Hovered())
                {
                    draw.RectFilled(rect, new Color32(255, 255, 255, 16), 4.0f);
                }

                Rect iconRect = Rect.FromCenterSize(new Vector2(rect.Center.x, rect.min.y + 6.0f + iconSize * 0.5f), new Vector2(iconSize, iconSize));
                DrawAssetIcon(draw, item, iconRect, iconSize * (item.IsItem ? 0.7f : 1.0f));
                if (!item.Up && !item.IsItem && HasItems(item.Entry!))
                    DrawFold(draw, item.Entry!, Rect.FromXYWH(rect.min.x + 2.0f, rect.min.y + 2.0f, 16.0f, 16.0f), i);
                Kit? tileKit = !item.Up && !item.IsItem && item.Entry!.IsFolder && _index is { HasKits: true } kitIndex ? KitRootOf(kitIndex, item.Entry.RelPath) : null;
                KitAssemblyInfo? tileAssembly = !item.Up && !item.IsItem && item.Entry!.IsFolder && _index?.HasKits == true ? AssemblyRootOf(item.Entry.RelPath) : null;
                if (tileAssembly is not null)
                {
                    Vector2 badge = new(MathF.Round(iconRect.max.x - iconSize * 0.16f), MathF.Round(iconRect.max.y - iconSize * 0.2f));
                    draw.CircleFilled(badge, iconSize * 0.2f, new Color32(30, 30, 30, 255));
                    draw.Icon(Icon.Puzzle, badge, iconSize * 0.26f, tileAssembly.Assembly.IsEditor ? KitGui.EditorColor : KitGui.RuntimeColor);
                    KitGui.Pill(draw, tileAssembly.Assembly.IsEditor ? KitPlatform.Editor : KitPlatform.Runtime, rect.max.x - 3.0f, rect.min.y + 10.0f);
                }
                else if (!item.Up && !item.IsItem && AssetScope.IsEditorOnly(item.Entry!.RelPath, item.Entry.IsFolder))
                    DrawEditorChip(draw, new Vector2(rect.max.x - EditorChipSize - 3.0f, rect.min.y + 3.0f));
                if (!item.Up && !item.IsItem && item.Entry!.ReadOnly && tileKit is null)
                    draw.Icon(Icon.Lock, new Vector2(rect.min.x + 10.0f, rect.max.y - lineHeight * 2.0f - 10.0f), 11.0f, Style.Color(StyleColor.TextDim));
                string label = Ellipsize(name, (int)(tile - 4.0f));
                float labelWidth = Gui.MeasureText(label).x;
                draw.Text(new Vector2(MathF.Round(rect.Center.x - labelWidth * 0.5f), rect.max.y - lineHeight * 2.0f - 1.0f),
                    selected ? Style.Color(StyleColor.TextSelected) : Style.Color(StyleColor.Text), label);
                if (!item.Up)
                {
                    string kind = item.IsItem ? ItemKindLabel(item.Item!) : tileAssembly is not null ? "Assembly" : tileKit is not null ? $"{tileKit.TypeLabel} Kit" : AssetIndex.LabelOf(item.Entry!.Kind);
                    float kindWidth = Gui.MeasureText(kind).x;
                    draw.Text(new Vector2(MathF.Round(rect.Center.x - kindWidth * 0.5f), rect.max.y - lineHeight - 2.0f), Style.Color(StyleColor.TextDim), kind);
                }

                HandleItemInput(hit, item, sectionIndex, rect, canvas.Bounds);
            }
        }

        private void DrawDetails()
        {
            const float headerHeight = 22.0f;
            float width = Gui.AvailableSize.x;
            bool showType = width >= 360.0f;
            bool showSize = width >= 280.0f;
            List<(DetailColumn Column, string Title, float X, float Width)> columns = new();
            float nameShare = 0.42f + (showType ? 0.0f : 0.16f) + (showSize ? 0.0f : 0.14f);
            float x = 0.0f;
            columns.Add((DetailColumn.Name, "Name", x, width * nameShare));
            x += width * nameShare;
            if (showType)
            {
                columns.Add((DetailColumn.Type, "Type", x, width * 0.16f));
                x += width * 0.16f;
            }
            if (showSize)
            {
                columns.Add((DetailColumn.Size, "Size", x, width * 0.14f));
                x += width * 0.14f;
            }
            columns.Add((DetailColumn.Modified, "Last modified", x, width - x));

            float height = headerHeight;
            foreach (Section section in _sections)
                height += RowHeight + section.Items.Count * RowHeight;
            float frameHeight = Math.Max(height + 1.0f, MathF.Floor(Gui.AvailableSize.y) - 1.0f);
            using var canvas = Gui.Canvas("##nav_details", new Vector2(width, frameHeight));
            Painter draw = canvas.Draw;
            if ((Gui.HitArea("##details_background", Rect.FromXYWH(0.0f, 0.0f, width, frameHeight)) & Result.RightClicked) != 0)
                OpenContextMenu(BackgroundMenu, _folder, 0);
            Color32 border = Style.Color(StyleColor.Border);
            Color32 text = Style.Color(StyleColor.Text);
            Color32 dim = Style.Color(StyleColor.TextDim);
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            Color32 evenRow = Style.Color(StyleColor.ToolbarBg);
            Color32 oddRow = new(42, 42, 42, 255);

            for (int c = 0; c < columns.Count; c++)
            {
                (DetailColumn column, string title, float cx, float cw) = columns[c];
                Rect cell = Rect.FromXYWH(cx, 0.0f, cw, headerHeight);
                Result hit;
                using (Gui.Id(c))
                    hit = Gui.HitArea("##detail_header", cell);
                Gui.Tooltip($"Sort by {title.ToLowerInvariant()}");
                bool active = column == _sortColumn;
                draw.RectFilled(cell, Style.Color(hit.Hovered() ? StyleColor.ButtonHover : StyleColor.Button));
                if (c > 0)
                    draw.Line(new Vector2(cx, 0.0f), new Vector2(cx, headerHeight), Style.Color(StyleColor.ToolbarBg));
                draw.PushClip(Rect.FromXYWH(cx, 0.0f, cw - 2.0f, headerHeight));
                draw.Text(new Vector2(cx + 8.0f, MathF.Round((headerHeight - Gui.MeasureText("A").y) * 0.5f)), active ? Style.Color(StyleColor.TextSelected) : text, title);
                if (active)
                {
                    float ax = cx + 8.0f + Gui.MeasureText(title).x + 9.0f;
                    float ay = headerHeight * 0.5f;
                    Color32 accent = Style.Color(StyleColor.Accent);
                    if (_sortDescending)
                        draw.TriangleFilled(new Vector2(ax - 4.0f, ay - 2.0f), new Vector2(ax + 4.0f, ay - 2.0f), new Vector2(ax, ay + 3.0f), accent);
                    else
                        draw.TriangleFilled(new Vector2(ax - 4.0f, ay + 2.0f), new Vector2(ax, ay - 3.0f), new Vector2(ax + 4.0f, ay + 2.0f), accent);
                }
                draw.PopClip();
                if (hit.Clicked())
                {
                    if (active)
                        _sortDescending = !_sortDescending;
                    else
                    {
                        _sortColumn = column;
                        _sortDescending = false;
                    }
                }
            }

            float y = headerHeight;
            for (int s = 0; s < _sections.Count; s++)
            {
                Section section = _sections[s];
                Rect bar = Rect.FromXYWH(0.0f, y, width, RowHeight);
                draw.RectFilled(bar, _sectionBg);
                draw.Line(new Vector2(0.0f, y), new Vector2(width, y), border);
                draw.Line(new Vector2(0.0f, y + RowHeight - 1.0f), new Vector2(width, y + RowHeight - 1.0f), border);
                DrawSectionBar(draw, bar, SectionLabel(section));
                y += RowHeight;

                for (int i = 0; i < section.Items.Count; i++)
                {
                    GridItem item = section.Items[i];
                    Rect rect = Rect.FromXYWH(0.0f, y, width, RowHeight);
                    Result hit;
                    using (Gui.Id(s * 100000 + i))
                        hit = Gui.HitArea("##detail_row", rect);
                    bool selected = !item.Up && string.Equals(_selected, item.Key, StringComparison.OrdinalIgnoreCase);
                    if (selected)
                    {
                        draw.RectFilled(rect, Style.Color(StyleColor.Selection));
                        draw.RectFilled(Rect.FromXYWH(0.0f, y, EditorStyle.SelectionBarWidth, RowHeight), Style.Color(StyleColor.Accent));
                    }
                    else
                    {
                        draw.RectFilled(rect, i % 2 == 0 ? evenRow : oddRow);
                        if (hit.Hovered())
                            draw.RectFilled(rect, new Color32(255, 255, 255, 16));
                    }

                    Color32 rowText = selected ? Style.Color(StyleColor.TextSelected) : text;
                    Color32 rowDim = selected ? Style.Color(StyleColor.TextSelected) : dim;
                    foreach ((DetailColumn column, _, float cx, float cw) in columns)
                    {
                        draw.PushClip(Rect.FromXYWH(cx, y, cw - 4.0f, RowHeight));
                        switch (column)
                        {
                            case DetailColumn.Name:
                            {
                                float indent = item.IsItem ? 18.0f : 0.0f;
                                if (!item.Up && !item.IsItem && HasItems(item.Entry!))
                                    DrawFold(draw, item.Entry!, Rect.FromXYWH(cx + 1.0f, y + 3.0f, 12.0f, RowHeight - 6.0f), s * 100000 + i);
                                DrawAssetIcon(draw, item, Rect.FromCenterSize(new Vector2(cx + 20.0f + indent, y + RowHeight * 0.5f), new Vector2(14.0f, 14.0f)), 14.0f);
                                draw.Text(new Vector2(cx + 34.0f + indent, y + textY), rowText, item.Up ? ".." : item.IsItem ? ItemLabel(item.Item!) : item.Entry!.DisplayName);
                                break;
                            }
                            case DetailColumn.Type:
                                draw.Text(new Vector2(cx + 8.0f, y + textY), rowDim, item.Up ? "Up one folder" : item.IsItem ? $"{ItemKindLabel(item.Item!)} from {item.Entry!.DisplayName}" : TypeLabel(item.Entry!));
                                break;
                            case DetailColumn.Size:
                                if (!item.Up && !item.IsItem)
                                    draw.Text(new Vector2(cx + 8.0f, y + textY), item.Entry!.IsFolder ? rowDim : rowText, SizeLabel(item.Entry!));
                                break;
                            default:
                                if (!item.Up && !item.IsItem)
                                    draw.Text(new Vector2(cx + 8.0f, y + textY), rowDim, item.Entry!.Modified.ToString("yyyy-MM-dd HH:mm"));
                                break;
                        }
                        draw.PopClip();
                    }
                    HandleItemInput(hit, item, 0, rect, canvas.Bounds);
                    y += RowHeight;
                }
            }
            for (int i = _sections[^1].Items.Count; y < frameHeight; i++)
            {
                draw.RectFilled(Rect.FromXYWH(0.0f, y, width, Math.Min(RowHeight, frameHeight - y)), i % 2 == 0 ? evenRow : oddRow);
                y += RowHeight;
            }
            draw.Rect(Rect.FromXYWH(0.0f, 0.0f, width, frameHeight), border, 3.0f);
        }

        private void HandleItemInput(Result hit, GridItem item, int sectionIndex, Rect rect, Rect canvasBounds)
        {
            if (!item.Up && !item.Entry!.IsFolder && (hit & Result.Active) != 0 && _press is null && !DragPayload.IsDragging)
                _press = item.IsItem
                    ? new AssetPress(new AssetRef(item.Entry.RelPath, item.Item!.Guid), item.Entry, $"{item.Entry.DisplayName} / {item.Item.Path}")
                    : new AssetPress(new AssetRef(item.Entry.RelPath), item.Entry, item.Entry.DisplayName);
            if (_press is { Moving: true })
                return;
            if (item.Up)
            {
                if ((hit & Result.DoubleClicked) != 0)
                {
                    string from = _folder;
                    Navigate(_folder[.._folder.LastIndexOf('/')]);
                    _selected = from;
                }
                return;
            }
            AssetEntry entry = item.Entry!;
            if (item.IsItem)
            {
                if (hit.Clicked())
                {
                    _selected = item.Key;
                    Selection.Set(new AssetRef(entry.RelPath, item.Item!.Guid));
                }
                if ((hit & Result.DoubleClicked) != 0)
                    ModelEditorPanel.Open(entry.RelPath).SelectItem(item.Item!);
                return;
            }
            if (hit.Clicked())
            {
                _selected = entry.RelPath;
                if (!entry.IsFolder)
                    Selection.Set(new AssetRef(entry.RelPath));
            }
            if ((hit & Result.DoubleClicked) != 0)
            {
                if (entry.IsFolder)
                    Navigate(entry.RelPath);
                else if (xg.editor.MaterialAsset.IsMaterial(entry.RelPath))
                    MaterialEditorPanel.Open(entry.RelPath);
                else if (xg.editor.ArchetypeAsset.IsArchetype(entry.RelPath))
                    ArchetypeEditorPanel.Open(entry.RelPath);
                else if (xg.editor.PrefabAsset.IsPrefab(entry.RelPath))
                    PrefabEditorPanel.Open(entry.RelPath);
                else if (xg.editor.PipelineAsset.IsPipeline(entry.RelPath))
                    PipelineEditorPanel.Open(entry.RelPath);
                else if (xg.editor.ControlProfileAsset.IsControlProfile(entry.RelPath))
                    ControlProfileEditorPanel.Open(entry.RelPath);
                else if (xg.editor.ChoreoGraphAsset.IsChoreoGraph(entry.RelPath))
                    ChoreoGraphEditorPanel.Open(entry.RelPath);
                else if (xg.editor.DispatchGraphAsset.IsDispatchGraph(entry.RelPath))
                    DispatchGraphPanel.OpenGraph(entry.RelPath);
                else if (entry.Kind is AssetKind.UIDocument or AssetKind.UITheme)
                    UICommands.Open(entry.RelPath);
                else if (ModelEditorPanel.IsModel(entry.RelPath))
                    ModelEditorPanel.Open(entry.RelPath);
                else if (xg.editor.SceneAsset.IsScene(entry.RelPath))
                {
                    string scenePath = entry.RelPath;
                    SceneDialogs.Guard(() => SceneManager.Open(scenePath));
                }
                else if (entry.Kind is AssetKind.Script or AssetKind.Shader)
                    ScriptEditor.Open(entry.FullPath);
                else
                    OpenFile(entry.FullPath);
            }
            if ((hit & Result.RightClicked) != 0)
            {
                _selected = entry.RelPath;
                OpenContextMenu(ItemMenu, entry.RelPath, sectionIndex);
            }
        }

        private void DrawContextPopup(int sectionIndex)
        {
            if (_contextSection == sectionIndex)
                _contextMenu.OnGUI();
        }

        // ------------------------------------------------------------
        // Rename and tag management
        // ------------------------------------------------------------

        private void OpenTagModal(string tag)
        {
            _tagEdit = tag;
            _tagRenameText.Text = tag;
            _tagDescriptionText.Text = _tags!.Description(tag);
            _tagConfirmDelete = false;
            _openTag = true;
        }

        private void DrawTagModal()
        {
            if (_openTag)
            {
                _openTag = false;
                Gui.OpenPopup(TagModalId);
            }
            using var modal = Gui.Modal(TagModalId, "Tag", new Vector2(360.0f, 0.0f));
            if (!modal.IsOpen || _tagEdit is null)
                return;
            AssetTags tags = _tags!;
            int count = tags.PathsWithTag(_tagEdit).Count();
            Gui.Label($"'{_tagEdit}' is on {count} asset(s)");
            Gui.Space(4.0f);
            Gui.Field("Name", _tagRenameText);
            Gui.Field("Description", _tagDescriptionText);
            Gui.Space(6.0f);
            using (Gui.Horizontal())
            {
                if (!_tagConfirmDelete)
                {
                    if (Gui.Button("Delete from all assets"))
                        _tagConfirmDelete = true;
                }
                else if (Gui.Button($"Really delete from {count} asset(s)"))
                {
                    tags.Delete(_tagEdit);
                    _tagInput.SetQuery(string.Join(' ', _tagInput.Query.Chips.Where(c => c.Tag != _tagEdit)));
                    Gui.ClosePopup();
                    return;
                }
                Gui.FlexibleSpace();
                if (Gui.Button("Cancel"))
                {
                    Gui.ClosePopup();
                    return;
                }
                if (Gui.Button("Save"))
                {
                    string name = AssetTags.NormalizeTag(_tagRenameText.Text);
                    if (name.Length > 0 && !name.StartsWith('@') && name != _tagEdit)
                    {
                        tags.Rename(_tagEdit, name);
                        _tagInput.SetQuery(string.Join(' ', _tagInput.Query.Chips.Select(c => c.Tag == _tagEdit ? c with { Tag = name } : c)));
                        _tagEdit = name;
                    }
                    tags.SetDescription(_tagEdit, _tagDescriptionText.Text);
                    Gui.ClosePopup();
                }
            }
        }

        private void OnAssetMoved(AssetMove move)
        {
            _folder = move.Apply(_folder);
            if (_selected is not null)
                _selected = move.Apply(_selected);
            if (_editTagsPath is not null)
                _editTagsPath = move.Apply(_editTagsPath);
            if (move.IsFolder)
            {
                List<string> expanded = _expanded.Select(move.Apply).ToList();
                _expanded.Clear();
                _expanded.UnionWith(expanded);
                _history.Remap(move.Apply);
                if (_mode == NavigatorMode.Directory)
                    _pathField.SetText(_folder, false);
            }
            AssetThumbnails.Clear();
        }

        private void DrawEditTagsModal()
        {
            if (_openEditTags)
            {
                _openEditTags = false;
                _editTags.Reset(true);
                Gui.OpenPopup(EditTagsModalId);
            }
            using var modal = Gui.Modal(EditTagsModalId, "Edit tags", new Vector2(340.0f, 0.0f));
            if (!modal.IsOpen || _editTagsPath is null)
                return;
            Gui.Label(AssetNames.DisplayPath(_editTagsPath));
            Gui.Space(4.0f);
            _editTags.OnAssetGUI(_tags!, _index, _editTagsPath);
            Gui.Space(6.0f);
            using (Gui.Horizontal())
            {
                Gui.FlexibleSpace();
                if (Gui.Button("Done"))
                    Gui.ClosePopup();
            }
        }

        // ------------------------------------------------------------
        // Icons, thumbnails and helpers
        // ------------------------------------------------------------
        // The fold arrow of a model that lists its imported items.
        private void DrawFold(Painter draw, AssetEntry entry, Rect rect, int id)
        {
            bool open = _expandedModels.Contains(entry.RelPath);
            Result hit;
            using (Gui.Id(id))
                hit = Gui.HitArea("##fold", rect);
            Gui.Tooltip(open ? "Hide the imported items" : "Show the imported items (submeshes, hierarchy)");
            if (hit.Hovered())
                draw.RectFilled(rect, new Color32(255, 255, 255, 24), 2.0f);
            Color32 color = Style.Color(hit.Hovered() ? StyleColor.Text : StyleColor.TextDim);
            if (open)
                DrawChevronDown(draw, rect.Center, color);
            else
                DrawChevronRight(draw, rect.Center, color);
            if (hit.Clicked() && !_expandedModels.Remove(entry.RelPath))
                _expandedModels.Add(entry.RelPath);
        }

        private void DrawAssetIcon(Painter draw, GridItem item, Rect rect, float size)
        {
            if (item.IsItem)
            {
                bool hierarchy = item.Item!.Kind == MeshAssets.HierarchyKind;
                draw.Icon(hierarchy ? Icon.Hierarchy : Icon.Submesh, rect.Center, size, hierarchy ? Style.Color(StyleColor.Icon) : new Color32(110, 190, 230, 255));
                return;
            }
            if (item.Up)
            {
                draw.Icon(Icon.Folder, rect.Center, size, Style.Color(StyleColor.TextDim));
                DrawLeftArrow(draw, new Vector2(rect.Center.x, rect.Center.y + size * 0.08f), Style.Color(StyleColor.ToolbarBg));
                return;
            }
            if (item.Entry!.IsFolder && _index is { HasKits: true } index && KitRootOf(index, item.Entry.RelPath) is Kit kit)
            {
                KitGui.KitIcon(draw, kit, rect.Center, size, kit.State == KitState.Error ? KitGui.ErrorColor : null);
                return;
            }
            AssetThumbnails.Draw(draw, rect, item.Entry!, size);
            if (item.Entry!.Kind == AssetKind.Prefab && PrefabCache.ProblemOf(item.Entry.RelPath) is string problem)
            {
                Vector2 badge = new(rect.max.x - MathF.Max(size * 0.18f, 6.0f), rect.min.y + MathF.Max(size * 0.18f, 6.0f));
                float radius = MathF.Max(size * 0.16f, 5.0f);
                draw.CircleFilled(badge, radius, PrefabStyle.Broken);
                draw.Icon(Icon.Warning, badge, radius * 1.3f, new Color32(255, 255, 255, 255));
                Gui.HitArea("##prefab_problem", Rect.FromCenterSize(badge, new Vector2(radius * 2.0f, radius * 2.0f)));
                Gui.Tooltip(problem);
            }
        }

        private string Ellipsize(string text, int width)
        {
            if (_ellipsized.TryGetValue((text, width), out string? cached))
                return cached;
            string result = text;
            if (Gui.MeasureText(text).x > width)
            {
                int length = text.Length;
                while (length > 1 && Gui.MeasureText(text[..length] + "…").x > width)
                    length--;
                result = text[..length] + "…";
            }
            if (_ellipsized.Count > 4096)
                _ellipsized.Clear();
            _ellipsized[(text, width)] = result;
            return result;
        }

        private IEnumerable<Suggestion> SuggestFolders(string text)
        {
            if (_index is null)
                yield break;
            string query = AssetIndex.Normalize(text);
            if (query.Length == 0)
                yield break;
            Color32 color = AssetIndex.IconColorOf(AssetKind.Folder);
            List<string> contains = new();
            foreach (string dir in _index.Directories)
            {
                if (dir.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    yield return new Suggestion(dir, null, Icon.Folder, color);
                else if (dir.Contains(query, StringComparison.OrdinalIgnoreCase))
                    contains.Add(dir);
            }
            foreach (string dir in contains)
                yield return new Suggestion(dir, null, Icon.Folder, color);
        }

        private static void OpenFile(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception e)
            {
                Debug.LogError($"[Navigator] Could not open {path}: {e.Message}");
            }
        }

        private static Rect Offset(Rect rect, Vector2 offset) => Rect.FromXYWH(rect.min.x + offset.x, rect.min.y + offset.y, rect.Width, rect.Height);

        private static float SegmentWidth(int count) => count * SegButton + (count - 1) * 2.0f + 2.0f;

        private static Rect[] SegmentCells(Painter draw, int count)
        {
            draw.RectFilled(Rect.FromXYWH(0.0f, -1.0f, SegmentWidth(count), SegHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            Rect[] cells = new Rect[count];
            for (int i = 0; i < count; i++)
                cells[i] = Rect.FromXYWH(1.0f + i * (SegButton + 2.0f), 0.0f, SegButton, SegHeight);
            return cells;
        }

        private static Result SegIcon(Painter draw, string id, Rect rect, Icon icon, string tip, bool on, bool enabled, ToggleDot dot = ToggleDot.None) =>
            ToggleButton.Draw(draw, id, rect, icon, null, null, null, tip, on, enabled, dot);

        private static Result SegGlyph(Painter draw, string id, Rect rect, string tip, bool on, bool enabled, Action<Painter, Vector2, Color32> glyph)
        {
            Result hit = ToggleButton.Draw(draw, id, rect, Icon.None, null, null, null, tip, on, enabled, ToggleDot.None);
            ToggleButton.Colors(on, enabled, null, out Color32 color, out _);
            glyph(draw, rect.Center, color);
            return hit;
        }

        private static void DrawLeftArrow(Painter draw, Vector2 c, Color32 color)
        {
            draw.Line(new Vector2(c.x + 5.0f, c.y), new Vector2(c.x - 5.0f, c.y), color, 1.5f);
            draw.Line(new Vector2(c.x - 5.0f, c.y), new Vector2(c.x - 1.0f, c.y - 4.0f), color, 1.5f);
            draw.Line(new Vector2(c.x - 5.0f, c.y), new Vector2(c.x - 1.0f, c.y + 4.0f), color, 1.5f);
        }

        private static void DrawRightArrow(Painter draw, Vector2 c, Color32 color)
        {
            draw.Line(new Vector2(c.x - 5.0f, c.y), new Vector2(c.x + 5.0f, c.y), color, 1.5f);
            draw.Line(new Vector2(c.x + 5.0f, c.y), new Vector2(c.x + 1.0f, c.y - 4.0f), color, 1.5f);
            draw.Line(new Vector2(c.x + 5.0f, c.y), new Vector2(c.x + 1.0f, c.y + 4.0f), color, 1.5f);
        }

        private static void DrawChevronDown(Painter draw, Vector2 c, Color32 color)
        {
            draw.TriangleFilled(new Vector2(c.x - 4.0f, c.y - 2.0f), new Vector2(c.x + 4.0f, c.y - 2.0f), new Vector2(c.x, c.y + 2.5f), color);
        }

        private static void DrawChevronRight(Painter draw, Vector2 c, Color32 color)
        {
            draw.Line(new Vector2(c.x - 2.0f, c.y - 4.0f), new Vector2(c.x + 2.0f, c.y), color, 1.2f);
            draw.Line(new Vector2(c.x + 2.0f, c.y), new Vector2(c.x - 2.0f, c.y + 4.0f), color, 1.2f);
        }

        private static void DrawRefresh(Painter draw, Vector2 c, Color32 color)
        {
            const int segments = 14;
            Span<Vector2> points = stackalloc Vector2[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                float angle = MathF.PI * (0.15f + 1.6f * i / segments);
                points[i] = new Vector2(c.x + MathF.Cos(angle) * 5.0f, c.y - MathF.Sin(angle) * 5.0f);
            }
            draw.Polyline(points, color, false, 1.4f);
            Vector2 end = points[segments];
            draw.TriangleFilled(new Vector2(end.x - 3.0f, end.y - 2.5f), new Vector2(end.x + 3.0f, end.y - 2.5f), new Vector2(end.x, end.y + 2.0f), color);
        }
    }
}
