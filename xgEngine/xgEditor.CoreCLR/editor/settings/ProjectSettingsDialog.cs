// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // File > Project Settings... (and the toolbar gear): a dockable window with a search field, labelled side tabs (one
    // per [ProjectSettingsPage], grouped), the page's cards and a footer. Every page edits a draft through its driver;
    // Apply writes all of them once every setting validates, Revert drops the drafts, and closing with changes asks
    // first (the window reopens until the answer). The Shared/Personal/Global toggles beside the search choose which cards
    // (and tabs) show; Apply, Revert and the error check always cover every page. The shell calls OnGUI every frame to run requests and the close check.
    public static class ProjectSettingsDialog
    {
        private const float TabsWidth = 190.0f;
        private const float FooterHeight = 24.0f;
        private const float FooterPadding = 8.0f;
        private const float CardChrome = 48.0f;
        private const float StorageHeight = 24.0f;
        private const float ButtonWidth = 80.0f;
        private const float FilterHeight = 22.0f;
        private const float FilterGap = 3.0f;
        private const float SwatchSize = 8.0f;
        private const float MinSearchWidth = 200.0f;
        private static readonly SettingsScope[] _allScopes = Enum.GetValues<SettingsScope>();
        private static readonly Color32 _errorColor = new(232, 96, 84, 255);
        private static readonly Color32 _personalColor = new(158, 120, 220, 255);
        private static readonly Color32 _globalColor = new(78, 176, 150, 255);

        private sealed class PageState
        {
            public required SettingsPageEntry Entry;
            public ISettingsDriver? Driver;
            public SettingsPageContext? Context;
            public string? Error;
            public IReadOnlyList<SettingsCard> Cards = Array.Empty<SettingsCard>();
            public int Errors;
            public int Matches;
            // The cards the scope filter lets through, and the search matches on the others.
            public IReadOnlyList<SettingsCard> Shown = Array.Empty<SettingsCard>();
            public int HiddenMatches;
            public bool Visible => !Filtering || Shown.Count > 0;
            public bool Dirty => Driver is { } driver && Safe(() => driver.HasPendingChanges);
        }

        private sealed class SettingsPanel : Panel
        {
            public override string Title => "Project Settings";
            public override DockSlot Slot => DockSlot.Floating;
            public override Rect? InitialRect => Rect.FromXYWH(200.0f, 80.0f, 900.0f, 600.0f);
            public override Icon PanelIcon => Icon.Settings;
            public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

            protected override void OnGUI() => DrawWindow();
        }

        private static readonly List<PageState> _pages = new();
        private static readonly TextBuffer _search = new(256);
        private static readonly HashSet<SettingsScope> _scopes = new(_allScopes);
        private static SettingsPanel? _panel;
        private static int _toolsVersion = -1;
        private static bool _open;
        private static bool _requested;
        private static string? _requestedPage;
        private static string? _requestedSearch;
        private static bool _closeNow;
        private static long _refreshedAt;
        private static int _selected;
        private static string? _applyMessage;
        private static int _hookFrames;
        private static string? _hook = Environment.GetEnvironmentVariable("XG_UI_TEST_SETTINGS");

        public static bool IsOpen => _open;

        private static bool Filtering => _scopes.Count < _allScopes.Length;

        // Opens the window (or brings it to front), on the named page (or its id) and with a search when given.
        public static void Open(string? page = null, string? search = null)
        {
            if (ProjectService.Current is null)
            {
                Debug.LogWarning("[Settings] Open a project first");
                return;
            }
            _requested = true;
            _requestedPage = page;
            _requestedSearch = search;
        }

        // Closes the window; with unsaved changes it asks first.
        public static void Close()
        {
            if (AnyDirty())
                AskClose();
            else
                _closeNow = true;
        }

        public static void OnGUI()
        {
            RunHook();
            if (_requested)
            {
                _requested = false;
                if (!_open)
                    Begin();
                if (_requestedPage is string name)
                    _selected = Math.Max(0, _pages.FindIndex(p => string.Equals(p.Entry.Name, name, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(p.Entry.Id, name, StringComparison.OrdinalIgnoreCase)));
                _search.Text = _requestedSearch ?? string.Empty;
                if (_requestedSearch is not null || _requestedPage is not null && _selected < _pages.Count && !_pages[_selected].Visible)
                    ShowAllScopes();
                _panel ??= new SettingsPanel();
                if (!_panel.IsRegistered)
                    _panel.Register();
                _panel.Open();
                _panel.Focus();
                return;
            }
            if (!_open)
                return;
            if (_closeNow)
            {
                _panel?.Close();
                End();
                return;
            }
            if (_panel is { IsOpen: false })
            {
                if (AnyDirty())
                {
                    _panel.Open();
                    AskClose();
                }
                else
                {
                    End();
                }
                return;
            }
            SyncPages();
            RefreshFiles();
        }

        // Once a second: settings files written by something else show their new values, without losing edits.
        private static void RefreshFiles()
        {
            long now = Environment.TickCount64;
            if (now - _refreshedAt < 1000)
                return;
            _refreshedAt = now;
            foreach (PageState page in _pages)
                if (page.Driver is SettingsFileDriver driver)
                    Safe(() =>
                    {
                        bool changed = driver.File.Refresh();
                        if (changed)
                            UndoDrafts.Settle(driver);
                        return changed;
                    });
        }

        private static void DrawWindow()
        {
            if (!_open)
                return;
            SyncPages();
            Refresh();
            DrawSearch();
            float bodyHeight = MathF.Max(Gui.AvailableSize.y - FooterHeight - FooterPadding * 2.0f, 100.0f);
            using (Gui.Horizontal(0.0f))
            {
                DrawTabs(bodyHeight);
                using ScrollAreaScope content = Gui.ScrollArea("##settings_content", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded);
                if (content.IsOpen)
                {
                    if (SettingsSearch.Terms(_search.Text) is { Length: > 0 } terms)
                        DrawResults(terms);
                    else if (_selected < _pages.Count && _pages[_selected].Visible)
                        DrawPage(_pages[_selected]);
                    else if (_pages.Count > 0)
                        DrawNone($"There are no {ScopeNames()} settings.", true);
                    else
                        Gui.Label("No settings pages are registered.");
                }
            }
            Gui.Space(2.0f);
            using (Gui.Horizontal(0.0f))
            {
                Gui.Space(FooterPadding);
                DrawFooter();
                Gui.Space(FooterPadding);
            }
        }

        private static void Begin()
        {
            _open = true;
            _closeNow = false;
            _applyMessage = null;
            _selected = 0;
            ShowAllScopes();
            _toolsVersion = -1;
            SyncPages();
        }

        private static void End()
        {
            foreach (PageState page in _pages)
                Dispose(page);
            _pages.Clear();
            _open = false;
            _closeNow = false;
        }

        private static void Dispose(PageState page)
        {
            if (page.Driver is { } driver)
                Safe(() =>
                {
                    UndoDrafts.Remove(driver);
                    driver.Dispose();
                    return true;
                });
            page.Driver = null;
        }

        // Picks up pages added or removed since the last frame (a project's editor scripts reloaded).
        private static void SyncPages()
        {
            if (Subsystem.Get<Tools>() is not Tools tools || tools.Version == _toolsVersion)
                return;
            _toolsVersion = tools.Version;
            SettingsPageEntry? current = _selected < _pages.Count ? _pages[_selected].Entry : null;
            List<PageState> next = new();
            foreach (SettingsPageEntry entry in tools.SettingsPages)
            {
                PageState? state = _pages.Find(p => ReferenceEquals(p.Entry, entry));
                if (state is null)
                {
                    state = new PageState { Entry = entry };
                    Create(state);
                }
                next.Add(state);
            }
            foreach (PageState gone in _pages.Where(p => !next.Contains(p)))
                Dispose(gone);
            bool changed = _pages.Count > 0 && (next.Count != _pages.Count || next.Except(_pages).Any());
            _pages.Clear();
            _pages.AddRange(next);
            if (changed)
                Debug.Log($"[Settings] Pages changed: {string.Join(", ", _pages.Select(p => p.Entry.Name))}");
            int index = current is null ? -1 : _pages.FindIndex(p => ReferenceEquals(p.Entry, current));
            _selected = index >= 0 ? index : Math.Clamp(_selected, 0, Math.Max(_pages.Count - 1, 0));
        }

        private static void Create(PageState state)
        {
            if (ProjectService.Current is not ProjectInfo project)
                return;
            SettingsPageContext context = state.Context = new()
            {
                ProjectRoot = project.Root,
                PageId = state.Entry.Id,
                Confirm = request => ConfirmDialog.Open(new ConfirmRequest
                {
                    Title = request.Title,
                    Message = request.Message,
                    Detail = request.Detail,
                    YesLabel = request.YesLabel,
                    NoLabel = request.NoLabel,
                    Confirm = request.Confirm,
                }),
                PromptName = request => CreateDialog.Open(new CreateRequest
                {
                    Title = request.Title,
                    Context = request.Context,
                    Name = request.Name,
                    Validate = request.Validate,
                    Commit = request.Commit,
                    DrawPreview = (draw, rect) => draw.Icon(state.Entry.Icon.Icon, rect.Center, 24.0f, state.Entry.Icon.Color),
                }),
                Show = () =>
                {
                    int index = _pages.IndexOf(state);
                    if (index < 0)
                        return;
                    _selected = index;
                    _search.Text = string.Empty;
                    if (!state.Visible)
                        ShowAllScopes();
                },
            };
            try
            {
                state.Driver = state.Entry.Page.CreateDriver(context);
                UndoDrafts.Add(state.Driver);
            }
            catch (Exception e)
            {
                state.Error = $"The page couldn't load its settings: {e.Message}";
                Debug.LogException(e);
            }
        }

        // Cards, error counts and search matches of every page, once a frame.
        private static void Refresh()
        {
            string[] terms = SettingsSearch.Terms(_search.Text);
            foreach (PageState page in _pages)
            {
                page.Cards = Array.Empty<SettingsCard>();
                page.Shown = Array.Empty<SettingsCard>();
                page.Errors = 0;
                page.Matches = 0;
                page.HiddenMatches = 0;
                if (page.Driver is not { } driver)
                    continue;
                try
                {
                    page.Cards = page.Entry.Page.Describe(driver);
                }
                catch (Exception e)
                {
                    page.Error ??= $"The page failed to describe its settings: {e.Message}";
                    continue;
                }
                page.Shown = Filtering ? page.Cards.Where(c => _scopes.Contains(c.Scope)).ToList() : page.Cards;
                foreach (SettingsCard card in page.Cards)
                {
                    bool shown = _scopes.Contains(card.Scope);
                    foreach (Setting setting in card.Settings)
                    {
                        if (setting.Error() is not null)
                            page.Errors++;
                        if (terms.Length > 0 && SettingsSearch.Matches(terms, page.Entry.Name, card.Title, setting.Label, setting.Keywords))
                        {
                            if (shown)
                                page.Matches++;
                            else
                                page.HiddenMatches++;
                        }
                    }
                }
            }
            if (_selected < _pages.Count && !_pages[_selected].Visible && _pages.FindIndex(p => p.Visible) is >= 0 and int first)
                _selected = first;
        }

        private static void ShowAllScopes() => _scopes.UnionWith(_allScopes);

        // Turning the last one off turns all of them on again.
        private static void ToggleScope(SettingsScope scope)
        {
            if (!_scopes.Remove(scope))
                _scopes.Add(scope);
            if (_scopes.Count == 0)
                ShowAllScopes();
        }

        private static string ScopeNames() => string.Join(" or ", _allScopes.Where(_scopes.Contains));

        private static (string Name, Color32 Color, string Tooltip) Describe(SettingsScope scope) => scope switch
        {
            SettingsScope.Shared => ("Shared", Style.Color(StyleColor.Accent), "Stored in ProjectSettings/ and committed with the project"),
            SettingsScope.Global => ("Global", _globalColor, "Stored in your user profile and used by every project"),
            _ => ("Personal", _personalColor, "Stored in UserSettings/, only on this machine; git ignores it"),
        };

        public static bool HasUnsavedPages => _open && AnyDirty();

        private static bool AnyDirty() => _pages.Any(p => p.Dirty);

        private static void DrawSearch()
        {
            float filters = _allScopes.Sum(FilterWidth) + FilterGap * (_allScopes.Length - 1);
            bool wrap = Gui.AvailableSize.x < filters + MinSearchWidth;
            using (Gui.Toolbar())
            {
                Gui.SearchField("##settings_search", _search, 0.0f);
                Gui.Tooltip("Search settings: page, card, setting or connection name");
                if (!wrap)
                    DrawFilters(filters);
            }
            if (wrap)
                using (Gui.Toolbar())
                    DrawFilters(filters);
        }

        private static float FilterWidth(SettingsScope scope) => MathF.Ceiling(Gui.MeasureText(Describe(scope).Name).x + SwatchSize + 32.0f);

        private static void DrawFilters(float width)
        {
            using var canvas = Gui.Canvas("##settings_filters", new Vector2(width, FilterHeight));
            Painter draw = canvas.Draw;
            float lineHeight = Gui.MeasureText("A").y;
            float x = 0.0f;
            foreach (SettingsScope scope in _allScopes)
            {
                (string name, Color32 color, string tooltip) = Describe(scope);
                bool on = _scopes.Contains(scope);
                Rect rect = Rect.FromXYWH(x, 0.0f, FilterWidth(scope), FilterHeight);
                bool clicked = ToggleButton.Draw(draw, "##settings_filter_" + name, rect, Icon.None, null, null, null,
                    $"Show {name} settings. {tooltip}", on, true, ToggleDot.Check).Clicked();
                Rect swatch = Rect.FromXYWH(x + 9.0f, (FilterHeight - SwatchSize) * 0.5f, SwatchSize, SwatchSize);
                draw.RectFilled(swatch, color, 2.0f);
                draw.Rect(swatch, Style.Color(StyleColor.SegmentBg), 2.0f);
                draw.Text(new Vector2(swatch.max.x + 6.0f, MathF.Round((FilterHeight - lineHeight) * 0.5f)),
                    Style.Color(on ? StyleColor.TextOnAccent : StyleColor.Text), name);
                if (clicked)
                    ToggleScope(scope);
                x += rect.Width + FilterGap;
            }
        }

        private static void DrawTabs(float height)
        {
            bool searching = SettingsSearch.Terms(_search.Text).Length > 0;
            List<PageState> pages = _pages.Where(p => p.Visible).ToList();
            List<SideTab> tabs = new(pages.Count);
            string? group = null;
            foreach (PageState page in pages)
            {
                SettingsPageEntry entry = page.Entry;
                ComponentIcon icon = entry.Icon;
                SideTab tab = new(entry.Attribute.Tooltip ?? entry.Name, icon.Icon, icon.Color)
                {
                    Label = entry.Name,
                    Heading = entry.Group is string name && name != group ? name : null,
                    Badge = searching ? page.Matches.ToString() : null,
                    Dot = page.Errors > 0 || page.Error is not null || page.Driver?.LoadError is not null ? _errorColor
                        : page.Dirty ? Style.Color(StyleColor.IconWarning) : null,
                };
                if (icon.Texture is not null)
                    tab.DrawIcon = (draw, center) => icon.Draw(draw, center, SideTabs.IconSize);
                group = entry.Group;
                tabs.Add(tab);
            }
            int current = _selected < _pages.Count ? pages.IndexOf(_pages[_selected]) : -1;
            int selected = searching ? -1 : current;
            SideTabs.DrawLabelled("##settings_tabs", new Vector2(TabsWidth, height), TabEdge.Left, tabs, ref selected);
            if (selected >= 0 && (selected != current || searching))
            {
                _selected = _pages.IndexOf(pages[selected]);
                if (searching)
                {
                    _search.Text = string.Empty;
                }
            }
        }

        private static void DrawPage(PageState page)
        {
            DrawPageHeader(page, null);
            if (page.Error is string error)
                DrawWarning(error);
            if (page.Driver?.LoadError is string load)
                DrawWarning(load);
            foreach (SettingsCard card in page.Shown)
                DrawCard(page, card, null, Array.Empty<string>());
        }

        private static void DrawResults(string[] terms)
        {
            int total = 0;
            foreach (PageState page in _pages)
            {
                if (page.Matches == 0)
                    continue;
                total += page.Matches;
                using (Gui.Id(page.Entry.Id))
                {
                    DrawPageHeader(page, $"{page.Matches} match{(page.Matches == 1 ? string.Empty : "es")}");
                    foreach (SettingsCard card in page.Shown)
                    {
                        List<Setting> matched = card.Settings.Where(s => SettingsSearch.Matches(terms, page.Entry.Name, card.Title, s.Label, s.Keywords)).ToList();
                        if (matched.Count > 0)
                            DrawCard(page, card, matched, terms);
                    }
                }
                Gui.Space(6.0f);
            }
            int hidden = _pages.Sum(p => p.HiddenMatches);
            if (hidden > 0)
                DrawNone((total == 0 ? $"No {ScopeNames()} settings match \"{_search.Text.Trim()}\". " : string.Empty) + $"{hidden} more in other settings.", true);
            else if (total == 0)
                DrawNone($"No settings match \"{_search.Text.Trim()}\".", false);
        }

        private static void DrawNone(string message, bool showAll)
        {
            float lineHeight = Gui.MeasureText("A").y;
            float textWidth = Gui.MeasureText(message).x;
            bool wrap = Gui.AvailableSize.x < textWidth + ButtonWidth + 18.0f;
            if (wrap)
                Gui.Label(message.Replace(". ", ".\n"));
            if (wrap && !showAll)
                return;
            using var canvas = Gui.Canvas("##settings_none", new Vector2(0.0f, wrap ? 26.0f : 40.0f));
            if (!wrap)
                canvas.Draw.Text(new Vector2(4.0f, MathF.Round(20.0f - lineHeight * 0.5f)), Style.Color(StyleColor.TextDim), message);
            Rect button = Rect.FromXYWH(wrap ? 0.0f : textWidth + 14.0f, wrap ? 2.0f : 9.0f, ButtonWidth, 22.0f);
            if (showAll && ToggleButton.Draw(canvas.Draw, "##settings_show_all", button, Icon.None, null, "Show All", null,
                "Show Shared, Personal and Global settings", false, true, ToggleDot.None).Clicked())
                ShowAllScopes();
        }

        private static void DrawPageHeader(PageState page, string? note)
        {
            SettingsPageEntry entry = page.Entry;
            float lineHeight = Gui.MeasureText("A").y;
            using var header = Gui.Canvas("##settings_page_header", new Vector2(0.0f, 30.0f));
            Painter draw = header.Draw;
            entry.Icon.Draw(draw, new Vector2(10.0f, 14.0f), 16.0f);
            float x = 26.0f;
            using (Gui.Font(FontStyle.Bold))
            {
                draw.Text(new Vector2(x, MathF.Round(14.0f - lineHeight * 0.5f)), Style.Color(StyleColor.Text), entry.Name);
                x += Gui.MeasureText(entry.Name).x + 10.0f;
            }
            string? dim = note ?? entry.Attribute.Tooltip;
            if (dim is not null)
                draw.Text(new Vector2(x, MathF.Round(14.0f - lineHeight * 0.5f)), Style.Color(StyleColor.TextDim), dim);
        }

        private static void DrawWarning(string message)
        {
            using (var card = Gui.Card("##settings_warning", "Can't Use This File", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
            {
                if (card.IsOpen)
                    Gui.Label(message);
            }
            Gui.Space(6.0f);
        }

        // A card: where it's stored, then its settings (or only those in matched, under their highlighted names).
        private static void DrawCard(PageState page, SettingsCard card, List<Setting>? matched, string[] terms)
        {
            using (Gui.Id(card.Title))
            {
                if (page.Context is { } context)
                {
                    float description = card.Description.Length > 0 ? Gui.MeasureText("A").y + 4.0f : 0.0f;
                    context.FillHeight = MathF.Max(Gui.AvailableSize.y - CardChrome - StorageHeight - description, 0.0f);
                }
                using (var scope = Gui.Card("##settings_card", card.Title, card.Icon, null, Style.Color(StyleColor.Icon)))
                {
                    if (scope.IsOpen)
                    {
                        DrawStorage(card);
                        if (card.Description.Length > 0)
                            Gui.Label(card.Description);
                        if (matched is null && card.DrawBody is { } body)
                        {
                            Safe(() =>
                            {
                                body();
                                return true;
                            });
                        }
                        else
                        {
                            foreach (Setting setting in matched ?? card.Settings)
                            {
                                if (matched is null && setting.SearchOnly)
                                    continue;
                                using (Gui.Id(setting.Key))
                                {
                                    if (matched is not null)
                                        DrawHighlighted($"{card.Title}  >  {setting.Label}", terms);
                                    Safe(() =>
                                    {
                                        setting.Draw();
                                        return true;
                                    });
                                    if (setting.Error() is string error)
                                        DrawError(error);
                                }
                            }
                        }
                    }
                }
                Gui.Space(6.0f);
            }
        }

        private static void DrawStorage(SettingsCard card)
        {
            (string chip, Color32 tint, string tooltip) = Describe(card.Scope);
            float lineHeight = Gui.MeasureText("A").y;
            using var canvas = Gui.Canvas("##settings_storage", new Vector2(0.0f, 20.0f));
            Painter draw = canvas.Draw;
            float width = Gui.MeasureText(chip).x + 12.0f;
            Rect rect = Rect.FromXYWH(0.0f, 1.0f, width, 18.0f);
            Color32 fill = tint;
            fill.a = 45;
            draw.RectFilled(rect, fill, 3.0f);
            draw.Rect(rect, tint, 3.0f);
            draw.Text(new Vector2(6.0f, MathF.Round(10.0f - lineHeight * 0.5f)), Style.Color(StyleColor.Text), chip);
            if (Gui.HitArea("##storage_chip", rect).Hovered())
                Gui.Tooltip(tooltip);
            if (card.File is string file)
                using (Gui.Font(FontStyle.Mono))
                    draw.Text(new Vector2(width + 8.0f, MathF.Round(10.0f - Gui.MeasureText("A").y * 0.5f)), Style.Color(StyleColor.TextDim), file);
        }

        private static void DrawHighlighted(string text, string[] terms)
        {
            float lineHeight = Gui.MeasureText("A").y;
            using var canvas = Gui.Canvas("##settings_path", new Vector2(0.0f, lineHeight + 4.0f));
            Painter draw = canvas.Draw;
            Color32 mark = Style.Color(StyleColor.Accent);
            mark.a = 90;
            foreach ((int start, int length) in SettingsSearch.Highlights(terms, text))
            {
                float x0 = Gui.MeasureText(text[..start]).x;
                float x1 = Gui.MeasureText(text[..(start + length)]).x;
                draw.RectFilled(Rect.FromXYWH(x0 - 1.0f, 1.0f, x1 - x0 + 2.0f, lineHeight + 2.0f), mark, 2.0f);
            }
            draw.Text(new Vector2(0.0f, 2.0f), Style.Color(StyleColor.TextDim), text);
        }

        private static void DrawError(string error)
        {
            float lineHeight = Gui.MeasureText("A").y;
            using var canvas = Gui.Canvas("##settings_error", new Vector2(0.0f, lineHeight + 4.0f));
            canvas.Draw.Icon(Icon.Error, new Vector2(7.0f, 2.0f + lineHeight * 0.5f), 12.0f, _errorColor);
            canvas.Draw.Text(new Vector2(18.0f, 2.0f), _errorColor, error);
        }

        private static void DrawFooter()
        {
            int dirty = _pages.Count(p => p.Dirty);
            int errors = _pages.Sum(p => p.Errors);
            int hidden = _pages.Count(p => (errors > 0 ? p.Errors > 0 : p.Dirty) && !p.Visible);
            string status = _applyMessage
                ?? (errors > 0 ? $"{errors} setting{(errors == 1 ? " needs" : "s need")} fixing before Apply"
                : dirty == 0 ? "No unsaved changes" : $"{dirty} page{(dirty == 1 ? " has" : "s have")} unsaved changes");
            if (hidden > 0)
                status += $" ({hidden} page{(hidden == 1 ? string.Empty : "s")} hidden by the filter)";
            float width = Gui.AvailableSize.x - FooterPadding * 2.0f;
            float lineHeight = Gui.MeasureText("A").y;
            using var canvas = Gui.Canvas("##settings_footer", new Vector2(width, FooterHeight));
            Painter draw = canvas.Draw;
            Color32 statusColor = errors > 0 ? _errorColor : dirty > 0 ? Style.Color(StyleColor.IconWarning) : Style.Color(StyleColor.TextDim);
            if (dirty > 0 || errors > 0)
                draw.CircleFilled(new Vector2(5.0f, FooterHeight * 0.5f), 3.5f, statusColor);
            draw.Text(new Vector2(dirty > 0 || errors > 0 ? 14.0f : 0.0f, MathF.Round((FooterHeight - lineHeight) * 0.5f)), statusColor, status);
            float y = (FooterHeight - 22.0f) * 0.5f;
            float x = width - ButtonWidth;
            bool apply = ToggleButton.Draw(draw, "##settings_apply", Rect.FromXYWH(x, y, ButtonWidth, 22.0f), Icon.None, null, "Apply", null,
                "Write every page's changes", true, dirty > 0, ToggleDot.None).Clicked();
            x -= ButtonWidth + 4.0f;
            bool revert = ToggleButton.Draw(draw, "##settings_revert", Rect.FromXYWH(x, y, ButtonWidth, 22.0f), Icon.None, null, "Revert", null,
                "Drop the changes on every page", false, dirty > 0, ToggleDot.None).Clicked();
            if (apply)
                ApplyAll();
            if (revert)
                RevertAll();
        }

        private static void AskClose()
        {
            int dirty = _pages.Count(p => p.Dirty);
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Unsaved Settings",
                Message = $"Discard the changes on {dirty} page{(dirty == 1 ? string.Empty : "s")}?",
                Detail = string.Join(", ", _pages.Where(p => p.Dirty).Select(p => p.Entry.Name)),
                YesLabel = "Discard",
                NoLabel = "Keep",
                Confirm = () =>
                {
                    RevertAll();
                    _closeNow = true;
                },
            });
        }

        // Applies every page, or none when any setting is invalid.
        public static void ApplyAll()
        {
            Refresh();
            int errors = _pages.Sum(p => p.Errors);
            if (errors > 0)
            {
                int first = _pages.FindIndex(p => p.Errors > 0);
                _selected = first;
                _search.Text = string.Empty;
                if (!_pages[first].Visible)
                    ShowAllScopes();
                _applyMessage = $"Nothing was written: {errors} setting{(errors == 1 ? " needs" : "s need")} fixing";
                Debug.LogWarning($"[Settings] Apply refused: {errors} invalid setting(s)");
                return;
            }
            int applied = 0;
            foreach (PageState page in _pages)
            {
                if (page.Driver is not { } driver || driver.LoadError is not null || !page.Dirty)
                    continue;
                try
                {
                    driver.Apply();
                    applied++;
                }
                catch (Exception e)
                {
                    Debug.LogError($"[Settings] {page.Entry.Name}: {e.Message}");
                }
            }
            _applyMessage = null;
            Debug.Log($"[Settings] Applied {applied} page(s)");
        }

        private static void RevertAll()
        {
            foreach (PageState page in _pages)
                if (page.Driver is { } driver)
                    Safe(() =>
                    {
                        driver.Revert();
                        return true;
                    });
            _applyMessage = null;
        }

        private static bool Safe(Func<bool> action)
        {
            try
            {
                return action();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
        }

        // XG_UI_TEST_SETTINGS=<page>[:search=<text>][:filter=<scope>[+<scope>]][:apply][:close]: opens the dialog 60 frames
        // in and sets the filter at 65; apply and close run 60 frames later.
        private static void RunHook()
        {
            if (_hook is null)
                return;
            _hookFrames++;
            string[] parts = _hook.Split(':');
            if (_hookFrames == 60)
            {
                string? search = parts.FirstOrDefault(p => p.StartsWith("search=", StringComparison.Ordinal))?["search=".Length..];
                Open(parts[0].Length > 0 ? parts[0] : null, search);
            }
            if (_hookFrames == 65 && parts.FirstOrDefault(p => p.StartsWith("filter=", StringComparison.Ordinal))?["filter=".Length..] is string filter)
            {
                _scopes.Clear();
                foreach (string scope in filter.Split('+'))
                    if (Enum.TryParse(scope, true, out SettingsScope value))
                        _scopes.Add(value);
                if (_scopes.Count == 0)
                    ShowAllScopes();
            }
            if (_hookFrames == 70)
                Debug.Log($"[Debug] Project Settings: {_pages.Count} page(s): {string.Join(", ", _pages.Select(p => $"{p.Entry.Name} ({p.Cards.Sum(c => c.Settings.Count)})"))}"
                    + (_search.Text.Length > 0 ? $"; search \"{_search.Text}\": {_pages.Sum(p => p.Matches)} match(es), {_pages.Sum(p => p.HiddenMatches)} hidden" : string.Empty)
                    + (Filtering ? $"; filter {string.Join("+", _allScopes.Where(_scopes.Contains))}: {string.Join(", ", _pages.Where(p => p.Visible).Select(p => p.Entry.Name))}" : string.Empty));
            if (_hookFrames == 120)
            {
                if (parts.Contains("apply"))
                    ApplyAll();
                if (parts.Contains("close"))
                {
                    if (AnyDirty())
                        AskClose();
                    else
                        _closeNow = true;
                }
            }
            if (_hookFrames > 120)
                _hook = null;
        }
    }
}
