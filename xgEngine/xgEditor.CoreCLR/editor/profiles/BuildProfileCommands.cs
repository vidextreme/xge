// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // What the Build Profiles panel, the File menu and the toolbar do with a profile.
    internal static class BuildProfileCommands
    {
        private sealed record Template(string Title, Icon Icon, string Note);

        private const int ReleaseTemplate = 0;
        private const int NoGraphicsCardTemplate = 2;
        private const int CopyTemplate = 3;
        private const string ThisComputer = "this computer";

        private static readonly Template[] _templates =
        {
            new("Release", Icon.Play, "For players: small and fast."),
            new("Development", Icon.Code, "For testing: debug symbols and a console."),
            new("No Graphics Card", Icon.Effects, "Low quality, half resolution and half-size textures."),
            new("Copy of the selected profile", Icon.Duplicate, "Starts with the same settings."),
        };
        private static readonly BuildSystem[] _systems = { BuildSystem.Windows, BuildSystem.Linux };

        private static readonly List<MenuCommand> _menu = new();
        private static string? _menuName;

        // Builds the profile, after saving its edits. With something to fix it shows the checks instead.
        public static void Build(BuildProfileStore.Entry entry, bool run)
        {
            if (ProjectService.Current is not { } project || BuildProfiles.Current is not { } store || GameBuilder.IsBuilding)
                return;
            if (entry.HasChanges && !BuildProfiles.Save(entry))
                return;
            string folder = store.FolderOf(entry);
            BuildProfile profile = entry.Profile.Clone();
            if (!GameBuilder.Start(profile, folder, record =>
                {
                    if (record is null)
                        return;
                    BuildProfilesPanel.OnBuilt(profile.Guid);
                    if (record.Built && profile.ShowFolder)
                        FileManager.OpenFolder(record.Folder);
                    if (record.Built && run)
                        GameBuilder.Run(record.Folder);
                }))
                BuildProfilesPanel.Show(entry);
        }

        // Keeps File > Build <active> named after the active profile.
        public static void UpdateMenu()
        {
            string name = BuildProfiles.Active?.Profile.Name ?? string.Empty;
            if (name == _menuName)
                return;
            _menuName = name;
            foreach (MenuCommand command in _menu)
                command.Dispose();
            _menu.Clear();
            void BuildActive(bool run)
            {
                if (BuildProfiles.Active is { } active)
                    Build(active, run);
                else
                    Debug.LogWarning("[Game] Open a project first");
            }
            _menu.Add(Menu.Add(name.Length > 0 ? $"File/Build {name.Replace('/', ' ')}" : "File/Build", () => BuildActive(false)));
            _menu.Add(Menu.Add("File/Build and Run", () => BuildActive(true)));
            _menu.Add(Menu.Add("File/Build Profiles...", () => BuildProfilesPanel.Show()));
            _menu.Add(Menu.Add("File/Project Settings...", () => ProjectSettingsDialog.Open()));
        }

        // ------------------------------------------------------------
        // Dialogs
        // ------------------------------------------------------------

        // Test hooks: the starting point the next Add dialog opens with, and opening its list of systems.
        internal static int HookTemplate;
        internal static bool HookSystems;

        public static void Add(BuildProfileStore.Entry? selected)
        {
            if (BuildProfiles.Current is not { } store)
                return;
            BuildSystem system = BuildProfile.CurrentSystem == BuildSystem.Linux ? BuildSystem.Linux : BuildSystem.Windows;
            int template = HookTemplate;
            HookTemplate = 0;
            bool listOpen = false;
            IReadOnlyList<Template> templates = selected is null ? _templates[..CopyTemplate] : _templates;
            CreateDialog.Open(new CreateRequest
            {
                Title = "Add Build Profile",
                Context = "ProjectSettings/BuildProfiles/",
                Extension = BuildProfile.Extension,
                CommitLabel = "Add",
                Suggest = () => CreateDialog.FreeName($"{BuildProfile.SystemName(system)} {(template == CopyTemplate ? "Copy" : templates[template].Title)}", n => store.NameProblem(n) is not null),
                DrawPreview = (draw, rect) => ProfileGui.SystemIcon(draw, system, rect.Center, 26.0f, ProfileGui.Blue),
                Validate = name => Problem(store, name, null),
                HoldsKeys = () => listOpen,
                DrawBelow = () =>
                {
                    bool changed = DrawSystem(ref system, ref listOpen);
                    return DrawTemplates(templates, ref template) || changed;
                },
                Commit = name => AddTo(store, FromTemplate(template, name, system, selected)),
            });
        }

        private static BuildProfile FromTemplate(int template, string name, BuildSystem system, BuildProfileStore.Entry? selected)
        {
            if (template == CopyTemplate && selected is not null)
            {
                BuildProfile copy = selected.Profile.Copy(name);
                copy.System = system;
                return copy;
            }
            BuildProfile profile = BuildProfile.Create(name, system, template != ReleaseTemplate);
            if (template != NoGraphicsCardTemplate)
                return profile;
            profile.Console = false;
            profile.SetOwn(BuildProfile.QualityTierKey, "low");
            profile.SetOwn(BuildProfile.ResolutionKey, "half");
            profile.SoftwareRendering = true;
            profile.Downscale = TextureScale.Half;
            return profile;
        }

        // The System row: a field that opens the list of systems.
        private static bool DrawSystem(ref BuildSystem system, ref bool open)
        {
            const float label = 58.0f, height = ProfileGui.RowHeight;
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f), field = width - label;
            Gui.Space(2.0f);
            bool clicked;
            using (var canvas = Gui.Canvas("##add_system", new Vector2(width, height)))
            {
                Painter draw = canvas.Draw;
                Rect rect = Rect.FromXYWH(label, 0.0f, field, height);
                Result hit = Gui.HitArea("##add_system_field", rect);
                Gui.Tooltip("The system the game runs on");
                float text = KitGui.TextY(0.0f, height), middle = height * 0.5f;
                draw.Text(new Vector2(0.0f, text), Style.Color(StyleColor.TextDim), "System");
                draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), 2.0f);
                draw.Rect(rect, Style.Color(open || hit.Hovered() ? StyleColor.AccentHover : StyleColor.Border), 2.0f);
                ProfileGui.SystemIcon(draw, system, new Vector2(label + 13.0f, middle), 13.0f, ProfileGui.Blue);
                draw.Text(new Vector2(label + 26.0f, text), Style.Color(StyleColor.Text), SystemLabel(system));
                if (system == BuildProfile.CurrentSystem)
                    draw.Text(new Vector2(width - 24.0f - Gui.MeasureText(ThisComputer).x, text), Style.Color(StyleColor.TextDim), ThisComputer);
                draw.TriangleFilled(new Vector2(width - 16.0f, middle - 2.0f), new Vector2(width - 8.0f, middle - 2.0f), new Vector2(width - 12.0f, middle + 3.0f), Style.Color(StyleColor.TextDim));
                clicked = hit.Clicked();
            }
            Rect item = Gui.ItemRect;
            if (clicked || HookSystems)
                Gui.OpenPopup("add_system_list");
            HookSystems = false;
            using var popup = Gui.Popup("add_system_list", new Vector2(item.min.x, item.max.y + 2.0f), new Vector2(field, 0.0f));
            open = popup.IsOpen;
            if (!popup.IsOpen)
                return false;
            using var rows = Gui.Canvas("##add_system_rows", new Vector2(field, _systems.Length * ProfileGui.ListRowHeight + 6.0f));
            for (int i = 0; i < _systems.Length; i++)
            {
                if (!ProfileGui.ListRow(rows.Draw, i, 4.0f + i * ProfileGui.ListRowHeight, field - 8.0f, SystemLabel(_systems[i]), _systems[i] == system, _systems[i],
                    note: _systems[i] == BuildProfile.CurrentSystem ? ThisComputer : string.Empty))
                    continue;
                system = _systems[i];
                Gui.ClosePopup();
                return true;
            }
            return false;
        }

        // Start From: one row per template, with what it is for.
        private static bool DrawTemplates(IReadOnlyList<Template> templates, ref int selected)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f), line = Gui.MeasureText("Ag").y, height = 2.0f * line + 10.0f, top = line + 8.0f;
            using var canvas = Gui.Canvas("##add_templates", new Vector2(width, top + templates.Count * height));
            Painter draw = canvas.Draw;
            draw.Text(new Vector2(0.0f, 4.0f), Style.Color(StyleColor.TextDim), "Start from");
            draw.RectFilled(Rect.FromXYWH(0.0f, top, width, templates.Count * height), Style.Color(StyleColor.SegmentBg), 3.0f);
            bool changed = false;
            for (int i = 0; i < templates.Count; i++)
            {
                Rect row = Rect.FromXYWH(0.0f, top + i * height, width, height);
                Result hit = Gui.HitArea("##template" + i, row);
                if (i == selected || hit.Hovered())
                    draw.RectFilled(row, Style.Color(i == selected ? StyleColor.Selection : StyleColor.HeaderBg), 2.0f);
                if (i == selected)
                    draw.RectFilled(Rect.FromXYWH(0.0f, row.min.y, 3.0f, height), Style.Color(StyleColor.Accent));
                draw.Icon(templates[i].Icon, new Vector2(18.0f, row.min.y + 5.0f + line * 0.5f), 14.0f, ProfileGui.Blue);
                draw.Text(new Vector2(34.0f, row.min.y + 5.0f), Style.Color(StyleColor.Text), templates[i].Title);
                draw.Text(new Vector2(34.0f, row.min.y + 5.0f + line), Style.Color(StyleColor.TextDim), templates[i].Note);
                if (!hit.Clicked() || i == selected)
                    continue;
                selected = i;
                changed = true;
            }
            return changed;
        }

        private static string SystemLabel(BuildSystem system) => BuildProfile.SystemName(system) + " x64";

        public static void Duplicate(BuildProfileStore.Entry entry)
        {
            if (BuildProfiles.Current is not { } store)
                return;
            CreateDialog.Open(new CreateRequest
            {
                Title = "Duplicate Build Profile",
                Context = "ProjectSettings/BuildProfiles/",
                Name = CreateDialog.FreeName(entry.Profile.Name, n => store.NameProblem(n) is not null),
                Extension = BuildProfile.Extension,
                DrawPreview = (draw, rect) => ProfileGui.SystemIcon(draw, entry.Profile.System, rect.Center, 26.0f, ProfileGui.Blue),
                Validate = name => Problem(store, name, null),
                Commit = name => AddTo(store, entry.Profile.Copy(name)),
            });
        }

        // Copies several profiles at once, named after them.
        public static void Duplicate(IReadOnlyList<BuildProfileStore.Entry> entries)
        {
            if (entries.Count == 1)
            {
                Duplicate(entries[0]);
                return;
            }
            if (BuildProfiles.Current is not { } store)
                return;
            List<BuildProfileStore.Entry> added = new();
            using IDisposable? group = AssetUndo.Group($"Duplicate {entries.Count} Build Profiles");
            foreach (BuildProfile profile in entries.Select(e => e.Profile).ToList())
            {
                BuildProfile copy = profile.Copy(CreateDialog.FreeName(profile.Name + " Copy", n => Problem(store, n, null) is not null));
                if (BuildProfiles.Try($"add {copy.Name}", () => added.Add(BuildProfiles.Add(store, copy))))
                    Debug.Log($"[Game] Added {BuildProfiles.DisplayPath(copy)}");
            }
            if (added.Count > 0)
                BuildProfilesPanel.Select(added);
        }

        public static void Save(IReadOnlyList<BuildProfileStore.Entry> entries)
        {
            foreach (BuildProfileStore.Entry entry in entries)
                BuildProfiles.Save(entry);
        }

        private static string? AddTo(BuildProfileStore store, BuildProfile profile)
        {
            BuildProfileStore.Entry? added = null;
            if (!BuildProfiles.Try($"add {profile.Name}", () => added = BuildProfiles.Add(store, profile)))
                return "It couldn't be created (see the Console)";
            Debug.Log($"[Game] Added {BuildProfiles.DisplayPath(profile)}");
            BuildProfilesPanel.Show(added);
            return null;
        }

        public static void Rename(BuildProfileStore.Entry entry)
        {
            if (BuildProfiles.Current is not { } store)
                return;
            RenameDialog.Open(new RenameRequest
            {
                Title = "Rename Build Profile",
                Context = "ProjectSettings/BuildProfiles/",
                Name = entry.Profile.Name,
                Extension = BuildProfile.Extension,
                DrawPreview = (draw, rect) => ProfileGui.SystemIcon(draw, entry.Profile.System, rect.Center, 26.0f, ProfileGui.Blue),
                Validate = name => Problem(store, name, entry),
                Commit = name => RenameTo(store, entry, name) ? null : "It couldn't be renamed (see the Console)",
            }, 2);
        }

        // Renames the profile and its file at once; other edits stay unsaved.
        public static bool RenameTo(BuildProfileStore store, BuildProfileStore.Entry entry, string name)
        {
            string before = entry.Profile.Name;
            if (name == before)
                return true;
            if (!BuildProfiles.Try($"rename {before}", () => BuildProfiles.Rename(store, entry, name)))
                return false;
            Debug.Log($"[Game] Renamed {before} to {name}");
            return true;
        }

        // Asks first. At least one profile stays.
        public static void Remove(IReadOnlyList<BuildProfileStore.Entry> entries)
        {
            if (BuildProfiles.Current is not { } store || !CanRemove(store, entries))
                return;
            bool many = entries.Count > 1;
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = many ? "Remove Build Profiles" : "Remove Build Profile",
                Message = many ? $"Remove {entries.Count} profiles?" : $"Remove {entries[0].Profile.Name}?",
                Detail = many ? "Their files are deleted. The games they built stay." : "Its file is deleted. The games it built stay.",
                YesLabel = "Remove",
                NoLabel = "Cancel",
                Confirm = () =>
                {
                    using IDisposable? group = AssetUndo.Group(many ? $"Remove {entries.Count} Build Profiles" : $"Remove Build Profile {entries[0].Profile.Name}");
                    foreach (BuildProfileStore.Entry entry in entries)
                        if (BuildProfiles.Try($"remove {entry.Profile.Name}", () => BuildProfiles.Remove(store, entry)))
                            Debug.Log($"[Game] Removed {BuildProfiles.DisplayPath(entry.Profile)}");
                },
            });
        }

        public static bool CanRemove(BuildProfileStore store, IReadOnlyList<BuildProfileStore.Entry> entries) =>
            entries.Count < store.Entries.Count && !entries.Any(e => IsBuilding(e.Profile));

        public static bool IsBuilding(BuildProfile profile) => GameBuilder.BuildOf(profile) is not null || BuildBatch.IsWaiting(profile);

        // Those of the profiles that can be built here now.
        public static List<BuildProfileStore.Entry> Ready(ProjectInfo project, BuildProfileStore store, IReadOnlyList<BuildProfileStore.Entry> entries) =>
            entries.Where(e => e.Profile.System == BuildProfile.CurrentSystem && BuildChecks.Run(project, e.Profile, store.FolderOf(e)).All(c => c.Level != CheckLevel.Error)).ToList();

        // Why a profile can't have the name, or null. except is the profile being renamed.
        public static string? Problem(BuildProfileStore store, string name, BuildProfileStore.Entry? except) =>
            name.Length == 0 ? "Enter a name" : AssetDatabase.ValidateName(name + BuildProfile.Extension) ?? store.NameProblem(name, except);
    }

    // The menu of the selected profiles in the Build Profiles panel.
    public sealed class BuildProfileContextMenu : IContextMenuTool
    {
        public const string Source = "buildProfiles.profile";

        public string ContextMenuGroup => "BuildProfile";

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == Source && context.TryGet<BuildProfileStore.Entry>(out _) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            List<BuildProfileStore.Entry> entries = context.Targets.OfType<BuildProfileStore.Entry>().ToList();
            if (entries.Count == 0 || BuildProfiles.Current is not { } store || ProjectService.Current is not { } project)
                return;
            BuildProfileStore.Entry entry = entries[0];
            bool idle = !GameBuilder.IsBuilding && !BuildBatch.IsRunning, here = entry.Profile.System == BuildProfile.CurrentSystem;
            if (entries.Count == 1)
            {
                menu.Item("Build", Icon.Component, () => BuildProfileCommands.Build(entry, false), enabled: idle && here);
                menu.Item("Build and Run", Icon.Play, () => BuildProfileCommands.Build(entry, true), enabled: idle && here);
                menu.Item("Set Active", Icon.Star, () => BuildProfiles.SetActive(entry), enabled: store.Active != entry);
                string folder = store.FolderOf(entry);
                bool exists = Directory.Exists(folder);
                menu.Item("Show Target Folder", Icon.FolderOpen, () => FileManager.OpenFolder(folder), enabled: exists, tooltip: exists ? folder : $"{folder} doesn't exist yet. A build makes it");
                menu.Separator();
                menu.Item("Duplicate...", Icon.Duplicate, () => BuildProfileCommands.Duplicate(entry));
                menu.Item("Rename...", Icon.Tag, () => BuildProfileCommands.Rename(entry));
                menu.Item("Remove", Icon.Trash, () => BuildProfileCommands.Remove(entries), enabled: BuildProfileCommands.CanRemove(store, entries));
                return;
            }
            menu.Item($"Build {entries.Count} Profiles", Icon.Component, () => BuildBatch.Start(BuildProfileCommands.Ready(project, store, entries)),
                enabled: idle && entries.Any(e => e.Profile.System == BuildProfile.CurrentSystem));
            menu.Separator();
            menu.Item($"Duplicate ({entries.Count})", Icon.Duplicate, () => BuildProfileCommands.Duplicate(entries));
            menu.Item($"Remove ({entries.Count})", Icon.Trash, () => BuildProfileCommands.Remove(entries), enabled: BuildProfileCommands.CanRemove(store, entries));
        }
    }

    // The active profile in the toolbar, with a list to choose another.
    internal static class BuildProfilePicker
    {
        private const string PopupId = "##build_profile_picker";
        internal const float Width = 190.0f;
        private const float RowHeight = ProfileGui.ListRowHeight;

        // Test hook: opens the list.
        internal static bool HookOpen;

        public static void OnGUI(float height, float top, float buttonHeight)
        {
            if (BuildProfiles.Current is not { } store)
                return;
            BuildProfileStore.Entry active = store.Active;
            bool open = HookOpen;
            HookOpen = false;
            using (var canvas = Gui.Canvas("##build_profile", new Vector2(Width, height)))
            {
                Rect rect = Rect.FromXYWH(0.0f, top, Width, buttonHeight);
                Result hit = Gui.HitArea("##build_profile_button", rect);
                Gui.Tooltip("The active build profile: Play Standalone and File > Build use it");
                ToggleButton.Background(canvas.Draw, rect, false, true, hit.Hovered(), false);
                Vector2 center = rect.Center;
                ProfileGui.SystemIcon(canvas.Draw, active.Profile.System, new Vector2(13.0f, center.y), 13.0f, ProfileGui.Blue);
                canvas.Draw.PushClip(Rect.FromXYWH(26.0f, top, Width - 46.0f, buttonHeight));
                canvas.Draw.Text(new Vector2(26.0f, KitGui.TextY(top, buttonHeight)), Style.Color(StyleColor.Text), active.Profile.Name);
                canvas.Draw.PopClip();
                canvas.Draw.TriangleFilled(new Vector2(Width - 15.0f, center.y - 2.0f), new Vector2(Width - 7.0f, center.y - 2.0f), new Vector2(Width - 11.0f, center.y + 3.0f), Style.Color(StyleColor.TextDim));
                open |= hit.Clicked();
            }
            Rect button = Gui.ItemRect;
            if (open)
                Gui.OpenPopup(PopupId);
            using var popup = Gui.Popup(PopupId, new Vector2(button.min.x, button.max.y - top + 3.0f), new Vector2(Width + 40.0f, 0.0f));
            if (!popup.IsOpen)
                return;
            float inner = Width + 32.0f;
            using var rows = Gui.Canvas("##build_profile_rows", new Vector2(Width + 40.0f, (store.Entries.Count + 1) * RowHeight + 9.0f));
            for (int i = 0; i < store.Entries.Count; i++)
            {
                BuildProfileStore.Entry entry = store.Entries[i];
                if (!ProfileGui.ListRow(rows.Draw, i, 4.0f + i * RowHeight, inner, entry.Profile.Name, entry == active, entry.Profile.System))
                    continue;
                BuildProfiles.SetActive(entry);
                Gui.ClosePopup();
            }
            float last = 9.0f + store.Entries.Count * RowHeight;
            rows.Draw.Line(new Vector2(4.0f, last - 3.0f), new Vector2(4.0f + inner, last - 3.0f), Style.Color(StyleColor.Border));
            if (!ProfileGui.ListRow(rows.Draw, store.Entries.Count, last, inner, "Build Profiles...", false, null))
                return;
            BuildProfilesPanel.Show();
            Gui.ClosePopup();
        }
    }
}
