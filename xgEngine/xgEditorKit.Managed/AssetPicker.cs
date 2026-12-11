// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg.imui;
using xg.math;

namespace xg.editor
{
    // Where an asset comes from. Pickers list sources in this order: the project, the engine's built-ins, then kits.
    public enum AssetSource
    {
        Project,
        BuiltIn,
        Kit,
    }

    // One asset offered by a picker: its GUID (32 hex digits), project-relative path, display name and source (Kit
    // names the kit when Source is Kit).
    public readonly record struct AssetChoice(string Guid, string Path, string Name, AssetSource Source = AssetSource.Project, string? Kit = null)
    {
        public string SourceKey => Source switch { AssetSource.BuiltIn => "builtin", AssetSource.Kit => "kit:" + (Kit ?? string.Empty), _ => "project" };

        public string SourceLabel => Source switch { AssetSource.BuiltIn => "Built-in", AssetSource.Kit => Kit ?? "Kit", _ => "Project" };
    }

    // The project's assets as pickers see them. The editor sets AssetBrowser.Current when a project opens.
    public interface IAssetBrowser
    {
        // Project-relative path of an asset GUID, or null when no asset has it.
        string? PathOf(string guid);
        // Assets of a Navigator kind ("mesh", "material", "image", "shader"; "texture" = images and render textures),
        // sorted by path.
        IReadOnlyList<AssetChoice> List(string kind);
        // The GUID of the last selected asset of that kind, or null.
        string? SelectedGuid(string kind);
        // Icon of a kind.
        Icon IconOf(string kind);
        // Colour of a kind's icon.
        Color32 IconColorOf(string kind) => Style.Color(StyleColor.Icon);
        // A thumbnail of the asset, or null (the field shows the kind icon).
        Texture? ThumbnailOf(string guid) => null;
        // Whether assets of a kind have thumbnails: their fields and drop-down rows are larger to show them.
        bool HasThumbnails(string kind) => kind is "material" or "archetype" or "mesh" or "image" or "texture";
        // Built-in engine assets of a kind, listed in their own source after the project.
        IReadOnlyList<AssetChoice> ListBuiltIn(string kind) => EngineAssets.List(kind);
        // The cooked collision of a model (project or built-in), or null when it has none.
        CollisionAssets.Summary? CollisionOf(string guid) => null;
        // The cooked collision items of a model without the combined item: meshes ("Body") and, for meshes with several
        // submeshes, submeshes ("Body/helmet"), with their item GUIDs and summaries, in file order.
        IReadOnlyList<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> CollisionItemsOf(string guid) =>
            Array.Empty<(string, string, CollisionAssets.Summary)>();
        // The user tags of an asset.
        IReadOnlyList<string> TagsOf(string guid) => Array.Empty<string>();
        // The user tags of the assets of a kind, with how many carry each, most used first.
        IReadOnlyList<TagCount> TagCounts(string kind) => Array.Empty<TagCount>();
        // The name of the kit an asset path belongs to, or null for project and built-in assets.
        string? KitOf(string path) => null;
    }

    public static class AssetBrowser
    {
        public static IAssetBrowser? Current { get; set; }

        public static string NameOf(string? guid)
        {
            if (string.IsNullOrEmpty(guid))
                return "None";
            string? path = Current?.PathOf(guid) ?? EngineAssets.PathOf(guid);
            return path is null ? $"Missing ({guid[..Math.Min(8, guid.Length)]})" : AssetNames.DisplayName(path);
        }
    }

    // An asset field: the value column shows the asset's name and source (click to pick). The popup drills from the
    // sources (Project, Built-in, then kits) through their folders to the assets of one kind, with None, the current
    // value and "Use Selected". Its search field takes text (name or folder) and tag chips: "@tag" must be on the asset,
    // "+tag" is one of several that may be, "@type:", "@ext:" and "@source:" are attributes; any search lists every
    // source's matches as one Results list. Assets in an Editor folder are editor-only: a runtime referrer (the
    // default; see Referrer) never lists them, and a field whose value is one shows an error. One instance per drawn
    // field (it keeps the search and the browsed folder).
    public sealed class AssetPicker
    {
        // Thumbnail sizes of fields (kinds with thumbnails), compact fields (submesh table rows) and drop-down rows.
        public const float FieldThumbnail = 40.0f;
        public const float CompactThumbnail = 32.0f;
        private const float PopupWidth = 300.0f;
        private const float LargePopupWidth = 340.0f;
        private const float ListMaxHeight = 300.0f;
        private const float LargeListMaxHeight = 400.0f;
        private const string EditorOnlyError = "Editor-only asset. A runtime asset can't reference it.";
        private static readonly string? _testOpen = Environment.GetEnvironmentVariable("XG_UI_TEST_ASSET_PICKER");
        private static readonly List<string?> _referrers = new();
        private static long _testFirstDrawn;
        private static bool _testOpened;

        private enum TargetKind
        {
            None,
            Pick,
            Source,
            Folder,
            Back,
        }

        private readonly record struct Target(TargetKind Kind, string Value = "", string Source = "");

        private readonly record struct Level(string Source, string Folder);

        private readonly TagField _search = new("##asset_search", TagFieldMode.Search);
        private readonly List<DrillRow> _rows = new();
        private readonly List<Target> _targets = new();
        private readonly PickerTags _tagSource = new();
        private Vector2 _popupPosition;
        private bool _open;
        private Level? _level;
        private string? _browsedFor;
        private Level? _browsedLevel;
        private bool _scrollToCurrent;
        private int _hidden;
        private int _results;
        private int _testLogFrames;

        // Extra choices listed first under ExtraHeader (the Model Editor's FBX materials not extracted yet). Their Guid is
        // a token the owner understands (PendingPrefix + name); while the value is one, the field shows its name in amber
        // with ExtraChip.
        public IReadOnlyList<AssetChoice>? Extra { get; set; }
        public string ExtraHeader { get; set; } = "From this file";
        public string ExtraChip { get; set; } = "not extracted";
        public const string PendingPrefix = "fbx:";

        // Which assets of the kind the popup offers (every source and "Use Selected"); null offers all.
        public Func<AssetChoice, bool>? Filter { get; set; }

        // The field's thumbnail size for kinds with thumbnails.
        public float ThumbnailSize { get; set; } = FieldThumbnail;

        // Whether the editor-only error shows as a line under the field (compact rows keep only the red outline and the
        // tooltip).
        public bool InlineError { get; set; } = true;

        // The asset whose fields are being drawn (project-relative path), for the editor-only rule. Pickers drawn without
        // a scope, or with a null path (scene actors, settings), count as runtime.
        public static string? CurrentReferrer => _referrers.Count > 0 ? _referrers[^1] : null;

        // Sets the referrer for the pickers drawn until the scope is disposed: using (AssetPicker.Referrer(path)) { ... }.
        public static ReferrerScope Referrer(string? referrerPath)
        {
            _referrers.Add(referrerPath);
            return new ReferrerScope(_referrers.Count);
        }

        public readonly struct ReferrerScope : IDisposable
        {
            private readonly int _depth;

            internal ReferrerScope(int depth) => _depth = depth;

            public void Dispose()
            {
                if (_depth > 0 && _referrers.Count >= _depth)
                    _referrers.RemoveRange(_depth - 1, _referrers.Count - _depth + 1);
            }
        }

        // Whether the current referrer may pick this choice.
        public static bool CanPick(in AssetChoice choice) => AssetScope.CanReference(CurrentReferrer, choice.Path);

        // guid: 32 hex digits, or empty for none. Returns true when the user picked another asset.
        // chip: optional dim text inside the field (a texture slot's usage), shown before the source.
        public bool Field(string id, string label, string kind, ref string guid, string? chip = null)
        {
            string popupId = "asset_picker##" + id;
            bool changed = false;
            using (Gui.Id(id))
            {
                IAssetBrowser? browser = AssetBrowser.Current;
                bool pending = guid.StartsWith(PendingPrefix, StringComparison.Ordinal);
                bool empty = string.IsNullOrEmpty(guid);
                Icon icon = empty ? Icon.None : pending ? Icon.File : browser?.IconOf(kind) ?? Icon.File;
                Color32 pendingColor = new(240, 196, 106, 255);
                Color32 iconColor = pending ? pendingColor : browser?.IconColorOf(kind) ?? Style.Color(StyleColor.Icon);
                Texture? thumbnail = empty || pending ? null : browser?.ThumbnailOf(guid);
                string text = pending ? guid[PendingPrefix.Length..] : AssetBrowser.NameOf(guid);
                bool large = browser?.HasThumbnails(kind) ?? false;
                string? path = empty || pending ? null : browser?.PathOf(guid) ?? EngineAssets.PathOf(guid);
                bool editorOnly = AssetScope.IsEditorOnly(path);
                bool blocked = path is not null && !AssetScope.CanReference(CurrentReferrer, path);
                string? source = path is null ? null : AssetScope.IsBuiltIn(path) ? "Built-in" : browser?.KitOf(path) ?? "Project";
                string? fieldChip = pending ? ExtraChip : JoinChips(chip, source, editorOnly ? "Editor" : null);
                Result row = Gui.PickerField(label, text, icon, iconColor, thumbnail, fieldChip, _open, large ? ThumbnailSize : 14.0f);
                Rect fieldRect = Gui.ItemRect;
                if (pending)
                    Gui.Draw.Rect(fieldRect, pendingColor, 2.0f, 1.0f);
                else if (blocked)
                    Gui.Draw.Rect(fieldRect, new Color32(222, 92, 80, 255), 2.0f, 1.0f);
                Gui.Tooltip(pending ? $"{text} from this file isn't extracted yet; it's assigned once it is" :
                    blocked ? $"{path}\n{EditorOnlyError}" :
                    path ?? (empty ? $"Click to pick a {kind}" : $"No asset has the GUID {guid}"));
                bool testField = !string.IsNullOrEmpty(_testOpen) && !_testOpened && TestKind is string testKind && (testKind == "1" || testKind == kind);
                if (testField && _testFirstDrawn == 0)
                    _testFirstDrawn = Environment.TickCount64;
                bool testOpen = testField && Environment.TickCount64 - _testFirstDrawn > 1500;
                _testOpened |= testOpen;
                if ((row & Result.Clicked) != 0 || testOpen)
                {
                    _popupPosition = new Vector2(MathF.Max(fieldRect.max.x - (large ? LargePopupWidth : PopupWidth), fieldRect.min.x), fieldRect.max.y + 2.0f);
                    _search.Clear(true);
                    _level = _browsedFor == guid ? _browsedLevel : null;
                    _scrollToCurrent = true;
                    if (testOpen)
                        ApplyTest(browser, kind);
                    Gui.OpenPopup(popupId);
                }
                bool wasOpen = _open;
                changed = DrawPopup(popupId, kind, ref guid);
                if (wasOpen && !_open)
                {
                    _browsedFor = guid;
                    _browsedLevel = _level;
                }
                if (blocked && InlineError)
                    Gui.PropertyLabel(" ", EditorOnlyError);
            }
            return changed;
        }

        private static string? JoinChips(params string?[] parts)
        {
            string text = string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
            return text.Length == 0 ? null : text;
        }

        private static string? TestKind => _testOpen?.Split(':')[0];

        private static string? TestOption(string name)
        {
            if (_testOpen is null)
                return null;
            foreach (string part in _testOpen.Split(':').Skip(1))
                if (part.StartsWith(name + "=", StringComparison.Ordinal))
                    return part[(name.Length + 1)..];
            return null;
        }

        // XG_UI_TEST_ASSET_PICKER=<kind>[:drill=<Source>/<folder>/...][:search=<text, @tag, +tag>]: opens at that folder
        // or with that search, and logs the rows a few frames later.
        private void ApplyTest(IAssetBrowser? browser, string kind)
        {
            if (TestOption("drill") is string drill)
            {
                string[] parts = drill.Split('/', StringSplitOptions.RemoveEmptyEntries);
                foreach (IGrouping<string, AssetChoice> source in Sources(browser, kind))
                {
                    if (parts.Length == 0 || !string.Equals(source.First().SourceLabel, parts[0], StringComparison.OrdinalIgnoreCase))
                        continue;
                    string root = RootOf(source);
                    string folder = string.Join('/', new[] { root }.Concat(parts.Skip(1)).Where(p => p.Length > 0));
                    _level = Collapse(source, new Level(source.Key, folder));
                }
            }
            if (TestOption("search") is string search)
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
            _testLogFrames = 12;
        }

        private bool DrawPopup(string popupId, string kind, ref string guid)
        {
            IAssetBrowser? browser = AssetBrowser.Current;
            bool large = browser?.HasThumbnails(kind) ?? false;
            float popupWidth = large ? LargePopupWidth : PopupWidth;
            using var popup = Gui.Popup(popupId, _popupPosition, new Vector2(popupWidth, 0.0f));
            _open = popup.IsOpen;
            if (!popup.IsOpen)
                return false;
            bool changed = false;
            List<IGrouping<string, AssetChoice>> sources = Sources(browser, kind);
            _tagSource.Update(browser, kind, sources);
            Gui.Space(4.0f);
            using (Gui.Horizontal())
            {
                Gui.Space(2.0f);
                using (Gui.Vertical())
                    _search.OnSearchGUI(_tagSource, "Search, @tag, +tag");
            }
            string? selected = browser?.SelectedGuid(kind);
            if (selected is not null)
            {
                AssetChoice choice = new(selected, browser!.PathOf(selected) ?? string.Empty, string.Empty);
                if ((Filter is { } accept && !accept(choice)) || !CanPick(choice))
                    selected = null;
            }
            if (selected is not null)
            {
                using (Gui.Horizontal())
                {
                    Gui.Space(2.0f);
                    if (Gui.Button("Use Selected"))
                    {
                        changed = selected != guid;
                        guid = selected;
                        Gui.ClosePopup();
                    }
                    Gui.Tooltip(AssetBrowser.NameOf(selected));
                }
            }

            string text = _search.SearchText;
            bool searching = !_search.Query.IsEmpty || text.Length > 0;
            string? currentPath = string.IsNullOrEmpty(guid) || guid.StartsWith(PendingPrefix, StringComparison.Ordinal) ? null : browser?.PathOf(guid) ?? EngineAssets.PathOf(guid);
            _rows.Clear();
            _targets.Clear();
            if (searching)
                BuildResults(browser, kind, sources, text, guid, large);
            else if (_level is { } level && sources.FirstOrDefault(s => s.Key == level.Source) is { } source)
                BuildFolder(browser, kind, source, level.Folder, guid, currentPath, large);
            else
            {
                _level = null;
                BuildTop(browser, kind, sources, guid, currentPath, large);
            }

            float width = popupWidth - 8.0f;
            if (searching)
                AssetDrillPopup.DrawLogicLine("##asset_logic", width, $"Results ({_results})", _search.Query.Logic(text));
            else if (_level is { } at && sources.FirstOrDefault(s => s.Key == at.Source) is { } browsed)
            {
                List<(string Label, Level? Level)> stops = Stops(browsed, at);
                List<string> crumbs = stops.Select(s => s.Label).ToList();
                int jump = AssetDrillPopup.DrawBreadcrumb("##asset_crumbs", width, crumbs, i => i == 0 ? "Back to every source" : $"Back to {crumbs[i]}");
                if (jump >= 0 && jump < stops.Count)
                    SetLevel(stops[jump].Level);
            }

            DrillResult result = AssetDrillPopup.DrawList("##asset_list", _rows, popupWidth, large ? LargeListMaxHeight : ListMaxHeight, ref _scrollToCurrent);
            if (result.Action != DrillAction.None)
            {
                Target target = _targets[result.Row];
                switch (target.Kind)
                {
                    case TargetKind.Pick:
                        changed = target.Value != guid;
                        guid = target.Value;
                        Gui.ClosePopup();
                        break;
                    case TargetKind.Source:
                    case TargetKind.Folder:
                        if (target.Kind == TargetKind.Folder)
                            _search.Clear(false);
                        Level next = new(target.Source, target.Value);
                        SetLevel(sources.FirstOrDefault(s => s.Key == target.Source) is { } into ? Collapse(into, next) : next);
                        break;
                    case TargetKind.Back:
                        if (_level is { } back && sources.FirstOrDefault(s => s.Key == back.Source) is { } from && Stops(from, back) is { Count: > 1 } path)
                            SetLevel(path[^2].Level);
                        else
                            SetLevel(null);
                        break;
                }
            }
            if (_hidden > 0)
            {
                string note = _hidden == 1 ? "1 editor-only asset hidden" : $"{_hidden} editor-only assets hidden";
                using var canvas = Gui.Canvas("##asset_hidden", new Vector2(width, AssetDrillPopup.RowHeight));
                canvas.Draw.Text(new Vector2(8.0f, MathF.Round((AssetDrillPopup.RowHeight - Gui.MeasureText(note).y) * 0.5f)), Style.Color(StyleColor.TextDim), note);
                Gui.HitArea("##asset_hidden_hit", Rect.FromXYWH(0.0f, 0.0f, width, AssetDrillPopup.RowHeight));
                Gui.Tooltip("Assets in a folder named Editor are editor-only, and runtime assets can't reference them. Editor assets may reference anything.");
            }
            if (_testLogFrames > 0 && --_testLogFrames == 0)
                Debug.Log($"[AssetPicker] {kind}: {(searching ? $"results {_results} for '{_search.Query.Logic(text)}'" : _level is { } l ? $"folder {l.Source}:{l.Folder}" : "sources")}, "
                    + $"{_rows.Count} rows ({string.Join(", ", _rows.Where(r => r.Kind == DrillRowKind.Choice).Take(12).Select(r => r.Label + (r.EditorOnly ? " [E]" : string.Empty)))}), {_hidden} editor-only hidden"
                    + $", referrer {CurrentReferrer ?? "runtime"}");
            return changed;
        }

        private void SetLevel(Level? level)
        {
            _level = level;
            _scrollToCurrent = true;
        }

        // The choices of a kind grouped by source, in order: project, built-in, then kits by name. Filter applies.
        private List<IGrouping<string, AssetChoice>> Sources(IAssetBrowser? browser, string kind)
        {
            IEnumerable<AssetChoice> all = (browser?.List(kind) ?? Array.Empty<AssetChoice>()).Concat(browser?.ListBuiltIn(kind) ?? EngineAssets.List(kind));
            if (Filter is { } accept)
                all = all.Where(c => accept(c));
            return all.GroupBy(c => c.SourceKey)
                .OrderBy(g => g.First().Source switch { AssetSource.Project => 0, AssetSource.BuiltIn => 1, _ => 2 })
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // The only subfolder of a folder with no assets of its own (pickable or hidden), or null: drilling into the
        // folder goes straight on into it.
        private string? SoleFolder(IGrouping<string, AssetChoice> source, string folder)
        {
            string? only = null;
            foreach (AssetChoice choice in source)
            {
                if (!IsUnder(choice.Path, folder))
                    continue;
                string rest = folder.Length == 0 ? choice.Path : choice.Path[(folder.Length + 1)..];
                int slash = rest.IndexOf('/');
                if (slash < 0)
                    return null;
                if (!CanPick(choice))
                    continue;
                string sub = folder.Length == 0 ? rest[..slash] : folder + "/" + rest[..slash];
                if (only is null)
                    only = sub;
                else if (!string.Equals(only, sub, StringComparison.OrdinalIgnoreCase))
                    return null;
            }
            return only;
        }

        private Level Collapse(IGrouping<string, AssetChoice> source, Level level)
        {
            while (SoleFolder(source, level.Folder) is string sub)
                level = level with { Folder = sub };
            return level;
        }

        // The levels Back and the breadcrumb stop at on the way to a folder: Sources, then every folder that doesn't
        // lead straight on, each labelled with the folders it covers ("xg.SampleKits.Motion/Materials").
        private List<(string Label, Level? Level)> Stops(IGrouping<string, AssetChoice> source, Level at)
        {
            string root = RootOf(source);
            string relative = RelativeFolder(root, at.Folder);
            string[] parts = relative.Length == 0 ? Array.Empty<string>() : relative.Split('/');
            List<(string Label, Level? Level)> stops = new() { ("Sources", null) };
            string label = source.First().SourceLabel;
            string path = root;
            for (int i = 0; ; i++)
            {
                bool last = i == parts.Length;
                if (last || SoleFolder(source, path) is null)
                {
                    stops.Add((label, new Level(at.Source, path)));
                    label = string.Empty;
                }
                if (last)
                    break;
                path = path.Length == 0 ? parts[i] : path + "/" + parts[i];
                label = label.Length == 0 ? parts[i] : label + "/" + parts[i];
            }
            return stops;
        }

        // The first folder every choice of a source shares ("Assets", "engine", "Kits/<kit>"), or "".
        private static string RootOf(IEnumerable<AssetChoice> source)
        {
            string? root = null;
            foreach (AssetChoice choice in source)
            {
                int slash = choice.Path.IndexOf('/');
                if (choice.Source == AssetSource.Kit && slash > 0 && choice.Path.IndexOf('/', slash + 1) is int second && second > 0)
                    slash = second;
                string first = slash > 0 ? choice.Path[..slash] : string.Empty;
                if (root is null)
                    root = first;
                else if (!string.Equals(root, first, StringComparison.OrdinalIgnoreCase))
                    return string.Empty;
            }
            return root ?? string.Empty;
        }

        private static string FolderOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash > 0 ? path[..slash] : string.Empty;
        }

        private static string RelativeFolder(string root, string folder) =>
            root.Length == 0 ? folder : folder.Length > root.Length ? folder[(root.Length + 1)..] : string.Empty;

        private static bool IsUnder(string path, string folder) =>
            folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

        private void BuildTop(IAssetBrowser? browser, string kind, List<IGrouping<string, AssetChoice>> sources, string guid, string? currentPath, bool large)
        {
            _hidden = 0;
            if (Extra is { Count: > 0 } extra)
            {
                AddHeader(ExtraHeader);
                foreach (AssetChoice choice in extra)
                    AddChoice(browser, kind, choice, guid, false, null, false);
            }
            _rows.Add(new DrillRow(DrillRowKind.Choice, "None", Current: guid.Length == 0));
            _targets.Add(new Target(TargetKind.Pick, string.Empty));
            if (currentPath is not null)
            {
                AddHeader("Current");
                string? currentKit = browser?.KitOf(currentPath);
                AssetSource currentSource = AssetScope.IsBuiltIn(currentPath) ? AssetSource.BuiltIn : currentKit is not null ? AssetSource.Kit : AssetSource.Project;
                AddChoice(browser, kind, new AssetChoice(guid, currentPath, AssetNames.DisplayName(currentPath), currentSource, currentKit),
                    guid, large, FolderOf(currentPath), true);
            }
            bool header = false;
            foreach (IGrouping<string, AssetChoice> source in sources)
            {
                int allowed = source.Count(c => CanPick(c));
                _hidden += source.Count() - allowed;
                if (allowed == 0)
                    continue;
                if (!header)
                    AddHeader("Sources");
                header = true;
                AssetChoice first = source.First();
                bool builtIn = first.Source == AssetSource.BuiltIn;
                Level opens = Collapse(source, new Level(source.Key, RootOf(source)));
                string tip = builtIn ? "The engine's built-in assets (read-only)" : first.Source == AssetSource.Kit ? $"The assets of the kit {first.SourceLabel}" : "The project's Assets folder";
                _rows.Add(new DrillRow(DrillRowKind.Choice, Stops(source, opens)[^1].Label, builtIn ? Icon.Data : Icon.Folder,
                    builtIn ? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.IconObject), allowed.ToString(),
                    tip, Pick: false, Drill: true,
                    InPath: currentPath is not null && source.Any(c => c.Guid == guid)));
                _targets.Add(new Target(TargetKind.Source, RootOf(source), source.Key));
            }
        }

        private void BuildFolder(IAssetBrowser? browser, string kind, IGrouping<string, AssetChoice> source, string folder, string guid, string? currentPath, bool large)
        {
            string root = RootOf(source);
            string relative = RelativeFolder(root, folder);
            List<(string Label, Level? Level)> stops = Stops(source, new Level(source.Key, folder));
            _rows.Add(new DrillRow(DrillRowKind.Back, $"Back to {(stops.Count > 1 ? stops[^2].Label : "Sources")}"));
            _targets.Add(new Target(TargetKind.Back));
            _hidden = 0;
            SortedDictionary<string, int> folders = new(StringComparer.OrdinalIgnoreCase);
            List<AssetChoice> here = new();
            foreach (AssetChoice choice in source)
            {
                if (!IsUnder(choice.Path, folder))
                    continue;
                if (!CanPick(choice))
                {
                    _hidden++;
                    continue;
                }
                string rest = folder.Length == 0 ? choice.Path : choice.Path[(folder.Length + 1)..];
                int slash = rest.IndexOf('/');
                if (slash < 0)
                    here.Add(choice);
                else
                {
                    string name = rest[..slash];
                    folders[name] = folders.TryGetValue(name, out int n) ? n + 1 : 1;
                }
            }
            if (folders.Count > 0)
                AddHeader("Folders");
            foreach ((string name, int count) in folders)
            {
                string path = folder.Length == 0 ? name : folder + "/" + name;
                string opens = Collapse(source, new Level(source.Key, path)).Folder;
                string label = opens.Length > path.Length ? name + opens[path.Length..] : name;
                _rows.Add(new DrillRow(DrillRowKind.Choice, label, Icon.Folder, Style.Color(StyleColor.IconObject), count.ToString(), path, Pick: false, Drill: true,
                    InPath: currentPath is not null && IsUnder(currentPath, path), EditorOnly: AssetScope.IsEditorOnly(path, true)));
                _targets.Add(new Target(TargetKind.Folder, path, source.Key));
            }
            if (here.Count > 0)
                AddHeader(relative.Length == 0 ? source.First().SourceLabel : source.First().SourceLabel + "/" + relative);
            foreach (AssetChoice choice in here)
                AddChoice(browser, kind, choice, guid, large, null, false);
        }

        private void BuildResults(IAssetBrowser? browser, string kind, List<IGrouping<string, AssetChoice>> sources, string text, string guid, bool large)
        {
            _hidden = 0;
            _results = 0;
            TagQuery query = _search.Query;
            bool Matches(in AssetChoice choice)
            {
                AssetChoice c = choice;
                if (text.Length > 0 && !c.Path.Contains(text, StringComparison.OrdinalIgnoreCase) && !c.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                    return false;
                return query.MatchesAll(tag => HasTag(browser, kind, c, tag));
            }
            if (Extra is { Count: > 0 } extra && query.IsEmpty)
                foreach (AssetChoice choice in extra)
                    if (Matches(choice))
                    {
                        AddChoice(browser, kind, choice, guid, false, null, false);
                        _results++;
                    }
            foreach (IGrouping<string, AssetChoice> source in sources)
            {
                foreach (AssetChoice choice in source.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
                {
                    if (!Matches(choice))
                        continue;
                    if (!CanPick(choice))
                    {
                        _hidden++;
                        continue;
                    }
                    AddChoice(browser, kind, choice, guid, large, FolderOf(choice.Path), true);
                    _results++;
                }
            }
        }

        private void AddHeader(string label)
        {
            _rows.Add(new DrillRow(DrillRowKind.Header, label));
            _targets.Add(default);
        }

        private void AddChoice(IAssetBrowser? browser, string kind, in AssetChoice choice, string guid, bool large, string? sub, bool showSource)
        {
            bool pending = choice.Guid.StartsWith(PendingPrefix, StringComparison.Ordinal);
            IReadOnlyList<string>? tags = pending || browser is null ? null : browser.TagsOf(choice.Guid);
            _rows.Add(new DrillRow(DrillRowKind.Choice, pending || choice.Path.Length == 0 ? choice.Name : AssetNames.DisplayName(choice.Path), pending ? Icon.File : browser?.IconOf(kind) ?? Icon.File,
                pending ? new Color32(240, 196, 106, 255) : browser?.IconColorOf(kind) ?? default, showSource ? choice.SourceLabel : null,
                choice.Path.Length > 0 && !pending ? choice.Path : null, Large: large && !pending, Sub: sub, Thumbnail: pending ? null : choice.Guid,
                Current: choice.Guid == guid, EditorOnly: AssetScope.IsEditorOnly(choice.Path), Tags: tags is { Count: > 0 } ? tags : null));
            _targets.Add(new Target(TargetKind.Pick, choice.Guid));
        }

        private static bool HasTag(IAssetBrowser? browser, string kind, in AssetChoice choice, string tag)
        {
            if (!tag.StartsWith('@'))
            {
                if (browser is null)
                    return false;
                foreach (string t in browser.TagsOf(choice.Guid))
                    if (string.Equals(t, tag, StringComparison.OrdinalIgnoreCase))
                        return true;
                return false;
            }
            int colon = tag.IndexOf(':');
            if (colon < 0)
                return false;
            string group = tag[1..colon];
            string value = tag[(colon + 1)..];
            return group switch
            {
                "source" => string.Equals(choice.SourceKey.Split(':')[0], value, StringComparison.OrdinalIgnoreCase) || string.Equals(choice.SourceKey, value, StringComparison.OrdinalIgnoreCase),
                "ext" => string.Equals(AssetNames.Extension(choice.Path).TrimStart('.'), value, StringComparison.OrdinalIgnoreCase),
                "type" => string.Equals(kind, value, StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }

        // The picker's tags: the user tags of the kind, and @type, @ext and @source over the listed choices.
        private sealed class PickerTags : ITagSource
        {
            private IReadOnlyList<TagCount> _user = Array.Empty<TagCount>();
            private readonly List<TagCount> _attributes = new();
            private Icon _kindIcon = Icon.File;
            private Color32 _kindColor;

            public void Update(IAssetBrowser? browser, string kind, List<IGrouping<string, AssetChoice>> sources)
            {
                _user = browser?.TagCounts(kind) ?? Array.Empty<TagCount>();
                _kindIcon = browser?.IconOf(kind) ?? Icon.File;
                _kindColor = browser?.IconColorOf(kind) ?? Style.Color(StyleColor.Icon);
                _attributes.Clear();
                int total = 0;
                Dictionary<string, int> exts = new(StringComparer.OrdinalIgnoreCase);
                foreach (IGrouping<string, AssetChoice> source in sources)
                {
                    int count = source.Count(c => CanPick(c));
                    total += count;
                    if (count > 0)
                        _attributes.Add(new TagCount("@source:" + source.Key.Split(':')[0], count));
                    foreach (AssetChoice choice in source)
                    {
                        string ext = AssetNames.Extension(choice.Path).TrimStart('.');
                        if (ext.Length > 0 && CanPick(choice))
                            exts[ext] = exts.TryGetValue(ext, out int n) ? n + 1 : 1;
                    }
                }
                if (total > 0)
                    _attributes.Insert(0, new TagCount("@type:" + kind, total));
                foreach ((string ext, int count) in exts.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                    _attributes.Add(new TagCount("@ext:" + ext, count));
            }

            public IReadOnlyList<TagCount> UserTags() => _user;

            public IReadOnlyList<TagCount> AttributeTags() => _attributes;

            public Icon IconOf(string tag) => tag.StartsWith("@type:") ? _kindIcon : tag.StartsWith("@ext:") ? Icon.File : tag.StartsWith("@source:") ? Icon.Folder : Icon.Tag;

            public Color32 ColorOf(string tag) => tag.StartsWith("@type:") ? _kindColor : tag.StartsWith('@') ? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.IconComponent);
        }
    }

    // [CollisionMesh] on a model AssetReference: lists only models whose cooked collision has what the sibling mode field
    // (a ColliderMeshMode: 0 = convex hull, 1 = triangle mesh) needs, and says so when the chosen model lacks it.
    [CustomPropertyDrawer(typeof(CollisionMeshAttribute))]
    public sealed class CollisionMeshDrawer : PropertyDrawer
    {
        private readonly CollisionMeshPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            CollisionMeshAttribute attribute = Attribute as CollisionMeshAttribute ?? new CollisionMeshAttribute();
            bool triangles = property.Sibling(attribute.ModeField) is { } mode && System.Convert.ToInt32(mode.Value) == 1;
            SerializedProperty? itemField = attribute.ItemField.Length > 0 ? property.Sibling(attribute.ItemField) : null;
            IAssetBrowser? browser = AssetBrowser.Current;
            AssetReference value = property.Value is AssetReference reference ? reference : default;
            string guid = value.IsNone ? string.Empty : value.ToString();
            ResourceGUID itemValue = itemField?.Value is ResourceGUID current ? current : default;
            string item = itemValue.IsZero ? string.Empty : itemValue.ToString();
            _picker.Triangles = triangles;
            if (_picker.Field(property.Name, label, ref guid, ref item))
            {
                property.Value = AssetReference.FromText(guid);
                if (itemField is not null)
                    itemField.Value = ParseGuid(item);
            }
            if (guid.Length == 0 || browser is null)
                return;
            CollisionAssets.Summary? picked = item.Length == 0 ? browser.CollisionOf(guid)
                : browser.CollisionItemsOf(guid).FirstOrDefault(i => string.Equals(i.ItemGuid, item, StringComparison.OrdinalIgnoreCase)) is { ItemGuid: not null } found ? found.Summary : null;
            if (picked is not { } s || (triangles ? !s.HasMesh : !s.HasHull))
                Gui.PropertyLabel(" ", picked is null && item.Length > 0 ? "That mesh has no collision any more: pick another"
                    : triangles ? "No triangle mesh here: set its Collision to Convex Hull and Triangle Mesh" : "No collision: set its Collision to Convex Hull");
        }

        public static ResourceGUID ParseGuid(string text) =>
            text.Length == 32 && ulong.TryParse(text[..16], System.Globalization.NumberStyles.HexNumber, null, out ulong hi) &&
            ulong.TryParse(text[16..], System.Globalization.NumberStyles.HexNumber, null, out ulong lo) ? new ResourceGUID(hi, lo) : default;
    }

    // The collision item is picked through the [CollisionMesh] field's drill-down, so its own row draws nothing.
    [CustomPropertyDrawer(typeof(CollisionItemAttribute))]
    public sealed class CollisionItemDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
        }
    }

    // Draws AssetReference fields as asset pickers; [AssetType("mesh")] on the field picks the kind (default any file).
    [CustomPropertyDrawer(typeof(AssetReference))]
    public sealed class AssetReferenceDrawer : PropertyDrawer
    {
        private readonly AssetPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            AssetReference value = property.Value is AssetReference reference ? reference : default;
            string kind = (FieldInfo is null ? null : TypeBridge.GetAttributeData(FieldInfo, typeof(AssetTypeAttribute)))?.ConstructorArguments
                .FirstOrDefault().Value as string ?? "other";
            string guid = value.ToString();
            if (_picker.Field(property.Name, label, kind, ref guid))
                property.Value = AssetReference.FromText(guid);
        }
    }
}
