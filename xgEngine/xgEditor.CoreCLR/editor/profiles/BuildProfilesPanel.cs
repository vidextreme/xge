// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Build Profiles panel: the project's profiles and what can be done with them at the left, the selected ones' checks
    // and builds in the middle, their settings at the right. Several can be selected (Ctrl+click, Shift+click) and edited
    // together.
    [PanelTool("Build Profiles", Icon = "Component", Unique = true, Priority = 36, Tooltip = "Named sets of build settings: edit, check and build games")]
    public sealed class BuildProfilesPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const float HeaderHeight = 28.0f;
        private const float ToolGap = 2.0f;
        private const float ListRowHeight = 24.0f;
        private const float ListGap = 6.0f;
        private const float CheckWidth = 26.0f;
        private const float WideEnough = 900.0f;
        private const float ClashButton = 52.0f;
        private const long CheckMilliseconds = 1000;
        private const int HookStart = 90;
        private const int HookPause = 20;

        private enum WorkPage
        {
            Overview,
            LastBuild,
            History,
        }

        private static readonly string[] _pages = { "Overview", "Last Build", "History" };
        private static readonly Icon[] _pageIcons = { Icon.Info, Icon.Stats, Icon.Clock };
        private static readonly (ProfilePage Page, Icon Icon, string Tooltip)[] _tabs =
        {
            (ProfilePage.All, Icon.Cards, "All settings"),
            (ProfilePage.Target, Icon.View, "Target: name, system, build and folder"),
            (ProfilePage.Content, Icon.Scene, "Content: the Start Scene"),
            (ProfilePage.Graphics, Icon.Effects, "Graphics: renderer and quality"),
            (ProfilePage.Textures, Icon.Image, "Textures: compression and size"),
            (ProfilePage.Scripts, Icon.Script, "Scripts: defines and kits"),
            (ProfilePage.Player, Icon.PlayWindow, "Player: window, title and version"),
            (ProfilePage.After, Icon.Pin, "After the build"),
        };

        private static readonly Color32 _clashFill = new(64, 54, 28, 255);
        private static readonly Color32 _clashText = new(226, 189, 92, 255);

        private static string[]? _hook = Environment.GetEnvironmentVariable("XG_UI_TEST_BUILD_GAME") is { Length: > 0 } hook ? hook.Split(',') : null;
        private static int _hookFrames;

        private readonly BuildProfileSettings _settings = new();
        private readonly ContextMenuHost _menu = new("##build_profile_menu");
        private readonly Dictionary<string, (long Time, string Key, List<BuildCheck> Checks)> _checks = new();
        private readonly ListSelection _selection = new();
        private WorkPage _page;
        private int _tab;

        public override string Title => "Build Profiles";
        public override string? MenuPath => "General/Build Profiles";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Component;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public JsonObject? SaveState() => new() { ["selected"] = _selection.Primary, ["page"] = _page.ToString(), ["tab"] = _tabs[_tab].Page.ToString() };

        public void LoadState(JsonObject state)
        {
            if (LayoutState.Text(state, "selected") is { } selected)
                _selection.Only(selected);
            _page = Enum.TryParse(LayoutState.Text(state, "page"), out WorkPage page) ? page : WorkPage.Overview;
            _tab = Enum.TryParse(LayoutState.Text(state, "tab"), out ProfilePage tab) ? Math.Max(Array.FindIndex(_tabs, t => t.Page == tab), 0) : 0;
        }

        // Opens the panel, on the checks of a profile when one is given, or on one of its settings tabs.
        internal static void Show(BuildProfileStore.Entry? entry = null, ProfilePage? tab = null)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<BuildProfilesPanel>().Any(p => p.IsOpen);
            BuildProfilesPanel panel = Open<BuildProfilesPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Focus();
            if (entry is null)
                return;
            panel._selection.Only(entry.Profile.Guid);
            panel._page = WorkPage.Overview;
            if (tab is { } page)
                panel.ShowTab(page);
        }

        // Selects several profiles in the open panel.
        internal static void Select(IReadOnlyList<BuildProfileStore.Entry> entries)
        {
            foreach (BuildProfilesPanel panel in ImUI.RegisteredPanels.OfType<BuildProfilesPanel>())
                panel._selection.Set(entries.Select(e => e.Profile.Guid));
        }

        // Shows what a finished build came to, when only its profile is selected.
        internal static void OnBuilt(string guid)
        {
            foreach (BuildProfilesPanel panel in ImUI.RegisteredPanels.OfType<BuildProfilesPanel>().Where(p => p._selection.Count == 1 && p._selection.Primary == guid && p._page == WorkPage.Overview))
                panel._page = WorkPage.LastBuild;
        }

        protected override void OnGUI()
        {
            if (ProjectService.Current is not { } project)
            {
                Gui.Label("Open a project to manage its build profiles.");
                return;
            }
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            BuildProfileStore store = BuildProfiles.For(project);
            ProfileSelection group = Selected(store);
            if (group.Many && ImUI.FocusedPanel == this && Gui.KeyPressed(Key.Escape, false) && Gui.InputState is { WantTextInput: false, PopupOpen: false })
            {
                _selection.Only(group.Profile.Guid);
                group = Selected(store);
            }
            BuildProfileStore.Entry entry = group.Primary;
            IReadOnlyList<BuildCheck> checks = group.Many ? group.Entries.SelectMany(e => ChecksOf(project, store, e)).OrderBy(c => c.Level).ToList() : ChecksOf(project, store, entry);
            DrawHeader(store, group, checks, size.x);

            float height = MathF.Max(size.y - HeaderHeight, 60.0f);
            if (size.x < WideEnough)
            {
                using var all = Gui.ScrollArea("##profiles_all", new Vector2(size.x, height), ScrollAreaFlags.Padded);
                if (!all.IsOpen)
                    return;
                DrawTools(project, store, group, checks);
                DrawList(project, store);
                DrawWork(project, store, group, checks);
                DrawPageTabs(checks, true);
                _settings.Draw(project, store, group, _tabs[_tab].Page);
                _menu.OnGUI();
                return;
            }
            float left = Math.Clamp(size.x * 0.2f, 252.0f, 292.0f), right = Math.Clamp(size.x * 0.3f, 320.0f, 420.0f);
            using (Gui.ScrollArea("##profiles_body", new Vector2(size.x, height), ScrollAreaFlags.NoScrollbars))
            using (Gui.Horizontal(0.0f))
            {
                using (var area = Gui.ScrollArea("##profiles_left", new Vector2(left, height), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        DrawTools(project, store, group, checks);
                        DrawList(project, store);
                    }
                using (var area = Gui.ScrollArea("##profiles_work", new Vector2(size.x - left - right - SideTabs.StripSize, height), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                        DrawWork(project, store, group, checks);
                DrawPageTabs(checks, false, height);
                using (var area = Gui.ScrollArea("##profiles_settings", new Vector2(right, height), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                        _settings.Draw(project, store, group, _tabs[_tab].Page);
            }
            _menu.OnGUI();
        }

        // The profiles in the order of the list: those for this system first.
        private static List<BuildProfileStore.Entry> InOrder(BuildProfileStore store) => store.Entries.OrderBy(e => e.Profile.System == BuildProfile.CurrentSystem ? 0 : 1).ToList();

        private static List<string> KeysOf(BuildProfileStore store) => InOrder(store).Select(e => e.Profile.Guid).ToList();

        private ProfileSelection Selected(BuildProfileStore store)
        {
            _selection.Keep(KeysOf(store), store.Active.Profile.Guid);
            List<BuildProfileStore.Entry> entries = InOrder(store).Where(e => _selection.Contains(e.Profile.Guid)).ToList();
            return new ProfileSelection(entries.First(e => e.Profile.Guid == _selection.Primary), entries);
        }

        private List<BuildCheck> ChecksOf(ProjectInfo project, BuildProfileStore store, BuildProfileStore.Entry entry)
        {
            string folder = store.FolderOf(entry), key = folder + "\n" + entry.Profile.ToJSON();
            if (_checks.TryGetValue(entry.Profile.Guid, out var known) && known.Key == key && Environment.TickCount64 - known.Time < CheckMilliseconds)
                return known.Checks;
            List<BuildCheck> checks = BuildChecks.Run(project, entry.Profile, folder);
            _checks[entry.Profile.Guid] = (Environment.TickCount64, key, checks);
            return checks;
        }

        private static void DrawHeader(BuildProfileStore store, ProfileSelection group, IReadOnlyList<BuildCheck> checks, float width)
        {
            BuildProfileStore.Entry entry = group.Primary;
            using var canvas = Gui.Canvas("##profiles_header", new Vector2(width, HeaderHeight));
            Painter draw = canvas.Draw;
            float cy = HeaderHeight * 0.5f, y = KitGui.TextY(0.0f, HeaderHeight), x = 26.0f;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight), Style.Color(StyleColor.ToolbarBg));
            draw.Line(new Vector2(0.0f, HeaderHeight - 0.5f), new Vector2(width, HeaderHeight - 0.5f), Style.Color(StyleColor.Border));
            if (group.Many)
            {
                string title = $"{group.Entries.Count} profiles";
                draw.Icon(Icon.Cards, new Vector2(14.0f, cy), 14.0f, ProfileGui.Blue);
                using (Gui.Font(FontStyle.Bold))
                {
                    draw.Text(new Vector2(x, y), Style.Color(StyleColor.Text), title);
                    x += Gui.MeasureText(title).x + 10.0f;
                }
                draw.Text(new Vector2(x, y), Style.Color(StyleColor.TextDim), string.Join(", ", group.Profiles.Select(p => p.Name)));
                return;
            }
            ProfileGui.SystemIcon(draw, entry.Profile.System, new Vector2(14.0f, cy), 14.0f, ProfileGui.Blue);
            using (Gui.Font(FontStyle.Bold))
            {
                draw.Text(new Vector2(x, y), Style.Color(StyleColor.Text), entry.Profile.Name);
                x += Gui.MeasureText(entry.Profile.Name).x + 8.0f;
            }
            if (entry.HasChanges)
            {
                KitGui.Dot(draw, new Vector2(x + 2.0f, cy), KitGui.WarnColor, 3.5f);
                x += 12.0f;
            }
            if (entry == store.Active)
                x += KitGui.Chip(draw, "Active", x, cy, false, KitGui.OkColor) + 6.0f;
            CheckLevel worst = checks.Count > 0 ? checks[0].Level : CheckLevel.Ok;
            int count = checks.Count(c => c.Level == worst);
            x += KitGui.Chip(draw, worst switch { CheckLevel.Error => $"{count} to fix", CheckLevel.Warning => count == 1 ? "1 warning" : $"{count} warnings", _ => "Ready" }, x, cy, false, ProfileGui.LevelColor(worst)) + 10.0f;
            using (Gui.Font(FontStyle.Mono))
                draw.Text(new Vector2(x, KitGui.TextY(0.0f, HeaderHeight)), Style.Color(StyleColor.TextDim), entry.IsSaved ? BuildProfiles.DisplayPath(entry.Profile) : "Not a file yet: Save makes it one");
        }

        // ------------------------------------------------------------
        // Left
        // ------------------------------------------------------------

        private void DrawTools(ProjectInfo project, BuildProfileStore store, ProfileSelection group, IReadOnlyList<BuildCheck> checks)
        {
            using var card = Gui.Card("##tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon));
            BuildProfileStore.Entry entry = group.Primary;
            bool building = GameBuilder.IsBuilding, many = group.Many;
            List<BuildProfileStore.Entry> batch = BuildBatch.Checked(store);
            List<BuildProfileStore.Entry> ready = many ? group.Entries.Where(e => e.Profile.System == BuildProfile.CurrentSystem && ChecksOf(project, store, e).All(c => c.Level != CheckLevel.Error)).ToList() : new();
            List<FolderClash> clashes = building || !many ? new() : BuildBatch.Clashes(store, ready);
            List<FolderClash> batchClashes = building ? new() : BuildBatch.Clashes(store, batch).Where(c => clashes.All(k => k.Text != c.Text)).ToList();

            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), half = (width - ToolGap) * 0.5f, each = ProfileGui.ButtonHeight + ToolGap;
            using var canvas = Gui.Canvas("##tool_buttons", new Vector2(width, 7 * each + clashes.Concat(batchClashes).Sum(c => ClashHeight(c, width))));
            Painter draw = canvas.Draw;
            float top = 0.0f;
            bool Tool(int column, Icon icon, Color32? color, string label, bool enabled, string? tooltip = null, bool wide = false, ToggleDot dot = ToggleDot.None) =>
                ToggleButton.Draw(draw, "##tool_" + label, Rect.FromXYWH(column * (half + ToolGap), top, wide ? width : half, ProfileGui.ButtonHeight),
                    icon, enabled ? color : null, label, null, tooltip, false, enabled, dot).Clicked() && enabled;
            void Clashes(List<FolderClash> found)
            {
                foreach (FolderClash clash in found)
                {
                    DrawClash(draw, clash, top, width);
                    top += ClashHeight(clash, width);
                }
            }

            bool mine = group.Profiles.Any(BuildProfileCommands.IsBuilding);
            if (many)
            {
                string? problem = ready.Count == 0 ? "None of them can be built here" : BuildBatch.Problem(store, ready);
                string tip = problem ?? $"Build side by side, up to {BuildBatch.AtOnce} at once: {string.Join(", ", ready.Select(e => e.Profile.Name))}" +
                    (ready.Count < group.Entries.Count ? ". The others have something to fix or are for another system" : string.Empty);
                if (Tool(0, Icon.Component, ProfileGui.Orange, $"Build {group.Entries.Count} Profiles", problem is null && !BuildBatch.IsRunning, tip, true))
                    BuildBatch.Start(ready);
            }
            else if (mine)
            {
                if (Tool(0, Icon.WinClose, null, "Cancel Build", true, BuildPages.CancelTip, true))
                    BuildBatch.Cancel(entry.Profile);
            }
            else
            {
                bool can = !building && checks.All(c => c.Level != CheckLevel.Error);
                string tip = building ? $"{GameBuilder.BuildingNames} is being built" : can ? $"Build into {store.FolderOf(entry)}" : "See the checks: something has to be fixed first";
                if (Tool(0, Icon.Component, ProfileGui.Orange, "Build", can, tip))
                    BuildProfileCommands.Build(entry, false);
                if (Tool(1, Icon.Play, ProfileGui.Green, "Build and Run", can, tip))
                    BuildProfileCommands.Build(entry, true);
            }
            top += each;
            Clashes(clashes);

            const string one = "Select one profile for this";
            if (Tool(0, Icon.Star, null, "Set Active", !many && store.Active != entry, many ? one : "Play Standalone and File > Build use the active profile"))
                BuildProfiles.SetActive(entry);
            string? folder = many ? null : BuildProfiles.HistoryOf(entry.Profile).FirstOrDefault(r => r.Built)?.Folder;
            if (Tool(1, Icon.FolderOpen, null, "Show Folder", folder is not null && Directory.Exists(folder), many ? one : "The folder of the last build"))
                FileManager.OpenFolder(folder!);
            top += each;

            List<BuildProfileStore.Entry> changed = group.Entries.Where(e => e.HasChanges).ToList();
            bool edited = changed.Count > 0, unsaved = !many && !entry.IsSaved;
            string count = many && edited ? $" ({changed.Count})" : string.Empty;
            if (Tool(0, Icon.Save, null, "Save" + count, edited || unsaved, edited || !unsaved ? "Save the changes" : "Make it a file the team can share", dot: edited ? ToggleDot.Accent : ToggleDot.None))
                BuildProfileCommands.Save(edited ? changed : group.Entries);
            if (Tool(1, Icon.Undo, null, "Revert" + count, edited, "Drop the changes"))
                changed.ForEach(store.Revert);
            top += each;

            if (Tool(0, Icon.Plus, ProfileGui.Blue, "Add Profile...", true, "Make another profile"))
                BuildProfileCommands.Add(entry);
            if (Tool(1, Icon.Duplicate, null, many ? $"Duplicate ({group.Entries.Count})" : "Duplicate...", true, many ? "Copy each of them" : null))
                BuildProfileCommands.Duplicate(group.Entries);
            top += each;

            if (Tool(0, Icon.Tag, null, "Rename...", !many, many ? one : null))
                BuildProfileCommands.Rename(entry);
            if (Tool(1, Icon.Trash, null, many ? $"Remove ({group.Entries.Count})" : "Remove", BuildProfileCommands.CanRemove(store, group.Entries),
                group.Entries.Count == store.Entries.Count ? "A project has at least one profile" : null))
                BuildProfileCommands.Remove(group.Entries);
            top += each;

            if (Tool(0, Icon.Settings, null, "Project Settings...", true, null, true))
                ProjectSettingsDialog.Open(GameSettingsPage.Id);
            top += each;
            if (BuildBatch.IsRunning)
            {
                if (Tool(0, Icon.WinClose, null, $"Cancel Batch ({BuildBatch.Done})", true, "Stop every build of the batch", true))
                    BuildBatch.Cancel();
                return;
            }
            string? why = BuildBatch.Problem(store, batch);
            if (Tool(0, Icon.Component, ProfileGui.Orange, $"Batch Build ({batch.Count})", why is null, why ?? $"Build side by side, up to {BuildBatch.AtOnce} at once: " + string.Join(", ", batch.Select(e => e.Profile.Name)), true))
                BuildBatch.Start();
            top += each;
            Clashes(batchClashes);
        }

        private static string[] ClashLines(FolderClash clash, float width) => ProfileGui.Wrap(clash.Text + ". Give each its own to build them together.", width - 30.0f - ClashButton);

        private static float ClashHeight(FolderClash clash, float width) => MathF.Max(ClashLines(clash, width).Length * Gui.MeasureText("Ag").y + 8.0f, ProfileGui.ButtonHeight + 6.0f) + ToolGap;

        // Why builds can't run side by side, with a button to the folder to change.
        private void DrawClash(Painter draw, FolderClash clash, float top, float width)
        {
            Rect box = Rect.FromXYWH(0.0f, top, width, ClashHeight(clash, width) - ToolGap);
            float line = Gui.MeasureText("Ag").y, y = MathF.Round(box.min.y + (box.Height - ClashLines(clash, width).Length * line) * 0.5f);
            draw.RectFilled(box, _clashFill, 3.0f);
            draw.Icon(Icon.Warning, new Vector2(12.0f, box.Center.y), 13.0f, KitGui.WarnColor);
            foreach (string text in ClashLines(clash, width))
            {
                draw.Text(new Vector2(24.0f, y), _clashText, text);
                y += line;
            }
            Rect button = Rect.FromXYWH(width - ClashButton - 3.0f, MathF.Round(box.Center.y - ProfileGui.ButtonHeight * 0.5f), ClashButton, ProfileGui.ButtonHeight);
            if (!ToggleButton.Draw(draw, "##clash_" + clash.Text, button, Icon.None, null, "Folder", null, $"Show the folder of {clash.Entry.Profile.Name}", false, true, ToggleDot.None).Clicked())
                return;
            _selection.Only(clash.Entry.Profile.Guid);
            ShowTab(ProfilePage.Target);
        }

        private void ShowTab(ProfilePage page) => _tab = Math.Max(Array.FindIndex(_tabs, t => t.Page == page), 0);

        private void DrawList(ProjectInfo project, BuildProfileStore store)
        {
            using var card = Gui.Card("##profiles", _selection.Count > 1 ? $"Profiles ({_selection.Count} of {store.Entries.Count} selected)" : "Profiles", Icon.Cards, null, Style.Color(StyleColor.Icon));
            List<BuildProfileStore.Entry> here = store.Entries.Where(e => e.Profile.System == BuildProfile.CurrentSystem).ToList(), other = store.Entries.Except(here).ToList();
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            int rows = store.Entries.Count + 1 + (other.Count > 0 ? 1 : 0);
            float list = rows * ListRowHeight + (other.Count > 0 ? ListGap : 0.0f);
            using var canvas = Gui.Canvas("##profile_rows", new Vector2(width, list));
            Painter draw = canvas.Draw;
            float y = 0.0f;
            void Group(string label, List<BuildProfileStore.Entry> entries)
            {
                draw.RectFilled(Rect.FromXYWH(0.0f, y, width, (entries.Count + 1) * ListRowHeight), Style.Color(StyleColor.SegmentBg), 3.0f);
                draw.Text(new Vector2(6.0f, KitGui.TextY(y, ListRowHeight)), Style.Color(StyleColor.TextDim), label);
                y += ListRowHeight;
                for (int i = 0; i < entries.Count; i++)
                {
                    Rect row = Rect.FromXYWH(0.0f, y, width, ListRowHeight);
                    ProfileGui.Stripe(draw, row, i + 1);
                    DrawRow(draw, project, store, entries[i], _selection.Contains(entries[i].Profile.Guid), row);
                    y += ListRowHeight;
                }
                y += ListGap;
            }
            Group($"This computer: {GameBuilder.Platform}", here);
            if (other.Count > 0)
                Group("Other systems", other);
        }

        // The check at the right of a row: whether Batch Build builds the profile.
        private static void DrawCheck(Painter draw, BuildProfileStore store, BuildProfileStore.Entry entry, bool here, Rect cell)
        {
            Result hit = Gui.HitArea("##check_" + entry.Profile.Guid, cell);
            Gui.Tooltip(here ? "Build it with Batch Build. Kept for you only" : $"Batch Build can't build it here: it needs a {BuildProfile.SystemName(entry.Profile.System)} computer");
            bool on = store.IsChecked(entry);
            Rect box = Rect.FromXYWH(MathF.Round(cell.Center.x) - 7.0f, MathF.Round(cell.Center.y) - 7.0f, 13.0f, 13.0f);
            Color32 border = Style.Color(here && (on || hit.Hovered()) ? StyleColor.AccentHover : StyleColor.TextDim);
            if (!here)
                border.a = 90;
            if (on && here)
            {
                draw.RectFilled(box, Style.Color(StyleColor.Accent), 2.0f);
                Vector2 center = box.Center;
                draw.Polyline(stackalloc Vector2[] { center + new Vector2(-3.5f, 0.0f), center + new Vector2(-1.0f, 2.5f), center + new Vector2(3.5f, -2.5f) }, Style.Color(StyleColor.TextOnAccent), false, 1.6f);
            }
            draw.Rect(box, border, 2.0f);
            if (here && hit.Clicked())
                BuildProfiles.Try("remember the check", () => store.SetChecked(entry, !on));
        }

        private void DrawRow(Painter draw, ProjectInfo project, BuildProfileStore store, BuildProfileStore.Entry entry, bool selected, Rect row)
        {
            BuildProfile profile = entry.Profile;
            bool here = profile.System == BuildProfile.CurrentSystem;
            Rect cell = new(new Vector2(row.max.x - CheckWidth, row.min.y), row.max);
            Result hit = Gui.HitArea("##profile_" + profile.Guid, new Rect(row.min, new Vector2(cell.min.x, row.max.y)));
            Gui.Tooltip($"{profile.Name}: {ProfileGui.BuildName(profile.Development)}, {BuildProfile.SystemName(profile.System)}");
            if (selected || hit.Hovered())
                draw.RectFilled(row, Style.Color(selected ? StyleColor.Selection : StyleColor.HeaderBg), 2.0f);
            if (selected)
                draw.RectFilled(Rect.FromXYWH(row.min.x, row.min.y, 3.0f, row.Height), Style.Color(StyleColor.Accent));
            DrawCheck(draw, store, entry, here, cell);
            float cy = row.Center.y, right = cell.min.x - 2.0f;
            ProfileGui.SystemIcon(draw, profile.System, new Vector2(row.min.x + 16.0f, cy), 13.0f, here ? ProfileGui.Blue : Style.Color(StyleColor.TextDim));
            if (GameBuilder.BuildOf(profile) is { } build)
                right -= KitGui.Chip(draw, $"{build.Progress * 100.0f:0}%", right, cy, true, Style.Color(StyleColor.AccentHover)) + 4.0f;
            else if (BuildBatch.IsWaiting(profile))
                right -= KitGui.Chip(draw, "Queued", right, cy, true, Style.Color(StyleColor.TextDim)) + 4.0f;
            else if (here && ChecksOf(project, store, entry) is { Count: > 0 } checks && checks[0].Level != CheckLevel.Ok)
            {
                ProfileGui.LevelIcon(draw, checks[0].Level, new Vector2(right - 6.0f, cy), 12.0f);
                right -= 18.0f;
            }
            if (entry == store.Active)
                right -= KitGui.Chip(draw, "Active", right, cy, true, KitGui.OkColor) + 4.0f;
            if (entry.HasChanges)
            {
                KitGui.Dot(draw, new Vector2(right - 4.0f, cy), KitGui.WarnColor, 3.0f);
                right -= 12.0f;
            }
            draw.PushClip(new Rect(new Vector2(row.min.x + 28.0f, row.min.y), new Vector2(right, row.max.y)));
            draw.Text(new Vector2(row.min.x + 28.0f, KitGui.TextY(row.min.y, row.Height)), Style.Color(here ? StyleColor.Text : StyleColor.TextDim), profile.Name);
            draw.PopClip();
            KeyModifiers keys = Gui.KeyModifiers;
            bool toggle = (keys & KeyModifiers.Ctrl) != 0, range = (keys & KeyModifiers.Shift) != 0;
            if (hit.Clicked())
                _selection.Click(profile.Guid, toggle, range, KeysOf(store));
            else if ((hit & Result.RightClicked) != 0 && !selected)
                _selection.Only(profile.Guid);
            if ((hit & Result.DoubleClicked) != 0 && !toggle && !range)
                BuildProfileCommands.Rename(entry);
            if ((hit & Result.RightClicked) != 0)
                _menu.Open(new ContextMenuContext(BuildProfileContextMenu.Source, Selected(store).Entries.ToArray<object>(), this));
        }

        // ------------------------------------------------------------
        // Middle and tabs
        // ------------------------------------------------------------

        private void DrawWork(ProjectInfo project, BuildProfileStore store, ProfileSelection group, IReadOnlyList<BuildCheck> checks)
        {
            BuildProfileStore.Entry entry = group.Primary;
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), each = MathF.Min((width - 2.0f * ToolGap) / 3.0f, 116.0f);
            using (var canvas = Gui.Canvas("##work_pages", new Vector2(width, ProfileGui.ButtonHeight + 4.0f)))
                for (int i = 0; i < _pages.Length; i++)
                    if (ToggleButton.Draw(canvas.Draw, "##page" + i, Rect.FromXYWH(i * (each + ToolGap), 0.0f, each, ProfileGui.ButtonHeight), _pageIcons[i], null, _pages[i], null, null, (int)_page == i, true, ToggleDot.None).Clicked())
                        _page = (WorkPage)i;
            switch (_page)
            {
                case WorkPage.LastBuild:
                    BuildPages.LastBuild(entry.Profile);
                    break;
                case WorkPage.History:
                    BuildPages.History(store, e =>
                    {
                        _selection.Only(e.Profile.Guid);
                        _page = WorkPage.LastBuild;
                    });
                    break;
                default:
                    if (group.Many)
                        BuildPages.Overview(store, group, e => ChecksOf(project, store, e), (e, page) =>
                        {
                            _selection.Only(e.Profile.Guid);
                            if (page is { } target)
                                ShowTab(target);
                        });
                    else
                        BuildPages.Overview(project, store, entry, checks, ShowTab);
                    break;
            }
        }

        private void DrawPageTabs(IReadOnlyList<BuildCheck> checks, bool row, float height = 0.0f)
        {
            Color32? DotOf(ProfilePage page) => checks.FirstOrDefault(c => c.Page == page && c.Level != CheckLevel.Ok) is { } check ? ProfileGui.LevelColor(check.Level) : null;
            if (row)
            {
                float width = MathF.Max(Gui.AvailableSize.x, 160.0f), each = MathF.Min((width - (_tabs.Length - 1) * ToolGap) / _tabs.Length, 40.0f);
                using var canvas = Gui.Canvas("##settings_tabs_row", new Vector2(width, ProfileGui.ButtonHeight + 4.0f));
                for (int i = 0; i < _tabs.Length; i++)
                    if (ToggleButton.Draw(canvas.Draw, "##tab" + i, Rect.FromXYWH(i * (each + ToolGap), 0.0f, each, ProfileGui.ButtonHeight), _tabs[i].Icon, DotOf(_tabs[i].Page), null, null, _tabs[i].Tooltip, _tab == i, true, ToggleDot.None).Clicked())
                        _tab = i;
                return;
            }
            List<SideTab> tabs = _tabs.Select((t, i) => new SideTab(t.Tooltip, t.Icon) { Dot = DotOf(t.Page), DividerBefore = i == 1 }).ToList();
            SideTabs.Draw("##settings_tabs", height, TabEdge.Left, tabs, ref _tab);
        }

        // ------------------------------------------------------------
        // Test hook
        // ------------------------------------------------------------

        // XG_UI_TEST_BUILD_GAME=<step>,... (one step every 20 frames from frame 90): open, select:<name>, also:<name> (Ctrl+click), range:<name> (Shift+click), menu (the context menu), page:<Overview |
        // LastBuild | History>, tab:<page>, active:<name>, add[:<template>], systems, ok, rename[:<name>], remove, check:<name>, batch, picker, save, own:<key>=<value>, renderer:<name>, software:<0 | 1>, textures:<compression>-<downscale>, list:<id> (opens a drop-down list), icon:<asset path>, folder:<path>, define:<name>, revert, duplicate, buildselected, build[:<folder>],
        // run[:<folder>], cancel[:<name>]. A step after build, run or batch waits for the end of the builds, except select, page and cancel.
        private static readonly string[] _whileBuilding = { "select", "page", "cancel" };

        internal static void UpdateHook()
        {
            if (_hook is null || ++_hookFrames < HookStart || (_hookFrames - HookStart) % HookPause != 0 || BuildProfiles.Current is not { } store || ((GameBuilder.IsBuilding || ProjectService.IsBuilding) && (_hook.Length == 0 || !_whileBuilding.Contains(_hook[0].Split(':')[0]))))
                return;
            if (_hook.Length == 0)
            {
                _hook = null;
                return;
            }
            string step = _hook[0], value = step.Contains(':') ? step[(step.IndexOf(':') + 1)..] : string.Empty;
            _hook = _hook[1..];
            BuildProfilesPanel panel = Open<BuildProfilesPanel>();
            ProfileSelection group = panel.Selected(store);
            BuildProfileStore.Entry entry = group.Primary;
            Debug.Log($"[Debug] Build Profiles: {step}");
            switch (step.Split(':')[0])
            {
                case "open":
                    Show(entry);
                    break;
                case "select" when store.Find(value) is { } named:
                    panel._selection.Only(named.Profile.Guid);
                    break;
                case "also" or "range" when store.Find(value) is { } named:
                    panel._selection.Click(named.Profile.Guid, step.StartsWith("also", StringComparison.Ordinal), step.StartsWith("range", StringComparison.Ordinal), KeysOf(store));
                    break;
                case "page" when Enum.TryParse(value, out WorkPage page):
                    panel._page = page;
                    break;
                case "tab" when Enum.TryParse(value, out ProfilePage tab):
                    panel._tab = Array.FindIndex(_tabs, t => t.Page == tab);
                    break;
                case "menu":
                    panel._menu.Open(new ContextMenuContext(BuildProfileContextMenu.Source, group.Entries.ToArray<object>(), panel), new Vector2(520.0f, 620.0f));
                    break;
                case "active" when store.Find(value) is { } named:
                    BuildProfiles.SetActive(named);
                    break;
                case "add":
                    BuildProfileCommands.HookTemplate = int.TryParse(value, out int template) ? template : 0;
                    BuildProfileCommands.Add(entry);
                    break;
                case "systems":
                    BuildProfileCommands.HookSystems = true;
                    break;
                case "ok":
                    CreateDialog.HookAnswer(true);
                    break;
                case "check" when store.Find(value) is { } named:
                    store.SetChecked(named, !store.IsChecked(named));
                    break;
                case "batch":
                    BuildBatch.Start();
                    break;
                case "rename" when value.Length > 0:
                    BuildProfileCommands.RenameTo(store, entry, value);
                    break;
                case "rename":
                    BuildProfileCommands.Rename(entry);
                    break;
                case "remove":
                    BuildProfileCommands.Remove(group.Entries);
                    break;
                case "duplicate":
                    BuildProfileCommands.Duplicate(group.Entries);
                    break;
                case "revert":
                    foreach (BuildProfileStore.Entry changed in group.Entries)
                        store.Revert(changed);
                    break;
                case "buildselected":
                    BuildBatch.Start(BuildProfileCommands.Ready(ProjectService.Current!, store, group.Entries));
                    break;
                case "picker":
                    BuildProfilePicker.HookOpen = true;
                    break;
                case "cancel" when store.Find(value) is { } named:
                    BuildBatch.Cancel(named.Profile);
                    break;
                case "cancel":
                    BuildBatch.Cancel();
                    break;
                case "save":
                    BuildProfileCommands.Save(group.Entries);
                    break;
                case "own" when value.Split('=') is [var key, var text]:
                    group.Each(p => p.SetOwn(key, text));
                    break;
                case "renderer":
                    group.Each(p => p.Renderer = value);
                    break;
                case "software":
                    group.Each(p => p.SoftwareRendering = value == "1");
                    break;
                case "textures" when value.Split('-') is [var compression, var scale]:
                    group.Each(p => (p.Compression, p.Downscale) = (Enum.Parse<ProfileCompression>(compression, true), Enum.Parse<TextureScale>(scale, true)));
                    break;
                case "list":
                    ProfileGui.HookList = value;
                    break;
                case "icon":
                    group.Each(p => p.SetOwn(BuildProfile.IconKey, ProjectService.Assets?.GuidOf(value) ?? string.Empty));
                    break;
                case "folder":
                    store.SetFolder(entry, value);
                    break;
                case "define":
                    BuildProfileSettings.AddDefine(group, value);
                    break;
                case "build" or "run":
                    if (value.Length > 0)
                        store.SetFolder(entry, value);
                    BuildProfileCommands.Build(entry, step.StartsWith("run", StringComparison.Ordinal));
                    break;
            }
        }
    }
}
