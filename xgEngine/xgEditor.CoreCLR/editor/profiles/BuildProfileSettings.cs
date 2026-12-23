// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The right side of the Build Profiles panel: the settings of the selected profiles, one card per page. Edits change
    // every selected profile, unsaved.
    internal sealed class BuildProfileSettings
    {
        private static readonly string[] _builds = { "Development", "Release" };
        private static readonly string[] _buildTips = { "For testing: the DEVELOPMENT define and debug symbols", "For players" };
        private static readonly string[] _systems = { "Windows", "Linux" };
        private static readonly string[] _tiers = { "Low", "Medium", "High" };
        private static readonly string[] _resolutions = { "Automatic", "Full", "Half" };

        private static readonly string[] _withoutGPU = { "No", "If Installed" };
        private static readonly string[] _withoutGPUTips =
        {
            "The game doesn't start without a graphics card",
            "Draws with the processor, which is slow. DX12 has what it needs in Windows; Vulkan needs a CPU driver on the player's computer",
        };
        private static readonly (string, string)[] _compressions =
        {
            ("Automatic", "What the system reads: BC here"),
            ("BC", "BC1 to BC5. Desktop graphics cards"),
            ("Uncompressed", "RGBA8: exact, and 4 to 8 times larger"),
        };
        private static readonly string[] _scales = { "None", "Half", "Quarter" };
        private static readonly string[] _scaleTips = { "Full size", "Half the width and height: a quarter of the size", "A sixteenth of the size" };

        private readonly AssetPicker _startScene = new();
        private readonly AssetPicker _icon = GameIcon.NewPicker();
        private readonly object _lock = new();
        private (string Guid, string Folder)? _browsed;
        private string? _defineError;

        public void Draw(ProjectInfo project, BuildProfileStore store, ProfileSelection group, ProfilePage page)
        {
            lock (_lock)
            {
                if (_browsed is { } browsed && store.Entries.FirstOrDefault(e => e.Profile.Guid == browsed.Guid) is { } target)
                    BuildProfiles.Try("remember the folder", () => store.SetFolder(target, browsed.Folder));
                _browsed = null;
            }
            GameSettingsData settings = GameSettingsBuilder.Collect(project);
            bool Shows(ProfilePage p) => page == ProfilePage.All || page == p;
            using (Gui.Id(group.Key))
            {
                if (Shows(ProfilePage.Target))
                    DrawTarget(project, store, group);
                if (Shows(ProfilePage.Content))
                    DrawContent(group, settings);
                if (Shows(ProfilePage.Graphics))
                    DrawGraphics(group, settings);
                if (Shows(ProfilePage.Textures))
                    DrawTextures(group);
                if (Shows(ProfilePage.Scripts))
                    DrawScripts(group);
                if (Shows(ProfilePage.Player))
                    DrawPlayer(group, settings);
                if (Shows(ProfilePage.After))
                    DrawAfter(group);
            }
        }

        private void DrawTarget(ProjectInfo project, BuildProfileStore store, ProfileSelection group)
        {
            using var card = Gui.Card("##target", "Target", Icon.View, null, Style.Color(StyleColor.Icon));
            if (group.Many)
                DrawOwnEach("Name");
            else
                DrawName(store, group.Primary);
            ProfileGui.Row(() =>
            {
                int system = Math.Max(Array.IndexOf(_systems, BuildProfile.SystemName(group.Profile.System)), 0);
                if (ProfileGui.Combo("System", ref system, _systems, group.Mixed(p => p.System)))
                    group.Each(p => p.System = system == 0 ? BuildSystem.Windows : BuildSystem.Linux);
                Gui.Tooltip("The system the game runs on");
            });
            if (group.Profiles.FirstOrDefault(p => p.System != BuildProfile.CurrentSystem) is { } other)
                ProfileGui.Note("##system_note", group.Many ? "A game is compiled on the system it's for. Profiles for another system can't be built on this computer."
                    : $"A game is compiled on the system it's for. Build this profile on a {BuildProfile.SystemName(other.System)} computer; it is saved with the project.", KitGui.WarnColor);
            int build = ProfileGui.Segments("##build", "Build", i => group.Share(p => p.Development == (i == 0)), _builds, _buildTips);
            if (build >= 0)
                group.Each(p => p.Development = build == 0);
            if (group.Many)
                DrawOwnEach("Folder");
            else
                DrawFolder(project, store, group.Primary);
        }

        // A row for what several profiles can't share.
        private static void DrawOwnEach(string label)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            using var canvas = Gui.Canvas("##each_" + label, new Vector2(width, ProfileGui.RowHeight));
            float x = ProfileGui.Label(canvas.Draw, label, width, "Select one profile to change it");
            canvas.Draw.Text(new Vector2(x + 6.0f, KitGui.TextY(0.0f, ProfileGui.RowHeight)), Style.Color(StyleColor.TextDim), "Each has its own");
        }

        private void DrawFolder(ProjectInfo project, BuildProfileStore store, BuildProfileStore.Entry entry)
        {
            string guid = entry.Profile.Guid, folder = store.FolderOf(entry);
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), label = KitGui.LabelWidth(width);
            using (Gui.Horizontal(0.0f))
            {
                using (var name = Gui.Canvas("##folder_label", new Vector2(label, ProfileGui.RowHeight)))
                    ProfileGui.Label(name.Draw, "Folder", width, "Kept for you only, not shared with the team");
                if (ProfileGui.PlainText("folder" + guid, "A new or empty folder", folder, width - label - 76.0f, out string changed))
                    BuildProfiles.Try("remember the folder", () => store.SetFolder(entry, changed.Trim().Trim('"')));
                Gui.Tooltip(folder);
                using var browse = Gui.Canvas("##browse", new Vector2(76.0f, ProfileGui.RowHeight));
                if (ToggleButton.Draw(browse.Draw, "##browse_button", Rect.FromXYWH(4.0f, 0.0f, 72.0f, ProfileGui.RowHeight), Icon.None, null, "Browse...", null, null, false, true, ToggleDot.None).Clicked())
                    FileDialog.OpenFolder(path =>
                    {
                        if (string.IsNullOrEmpty(path))
                            return;
                        lock (_lock)
                            _browsed = (guid, path);
                    }, Directory.Exists(folder) ? folder : project.Root);
            }
        }

        private static void DrawName(BuildProfileStore store, BuildProfileStore.Entry entry)
        {
            string name = entry.Profile.Name;
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), label = KitGui.LabelWidth(width), extension;
            using (Gui.Font(FontStyle.Mono))
                extension = MathF.Ceiling(Gui.MeasureText(BuildProfile.Extension).x) + 16.0f;
            bool commit;
            string typed;
            using (Gui.Horizontal(0.0f))
            {
                using (var title = Gui.Canvas("##name_label", new Vector2(label, ProfileGui.RowHeight)))
                    ProfileGui.Label(title.Draw, "Name", width, "The name of the profile and of its file. Enter, or leaving the field, renames it");
                commit = ProfileGui.CommitText("name" + entry.Profile.Guid, "Name", name, width - label - extension, out typed);
                NameDialog.DrawExtension(BuildProfile.Extension);
            }
            string? problem = typed == name ? null : BuildProfileCommands.Problem(store, typed, entry);
            if (problem is not null)
                ProfileGui.Note("##name_problem", $"{problem}. It is still called {name}.", KitGui.WarnColor);
            else if (commit)
                BuildProfileCommands.RenameTo(store, entry, typed);
        }

        private void DrawContent(ProfileSelection group, GameSettingsData project)
        {
            using var card = Gui.Card("##content", "Content", Icon.Scene, null, AssetIndex.IconColorOf(AssetKind.Scene));
            string scene = group.Profile.OwnText(BuildProfile.StartSceneKey) ?? project.StartScene;
            string projectScene = ProjectService.Assets?.PathOf(project.StartScene) is { } path ? AssetNames.DisplayName(path) : "None";
            OwnText(group, BuildProfile.StartSceneKey, project.StartScene, projectScene, () => ProfileGui.Row(() =>
            {
                _startScene.Mixed = group.Mixed(p => p.OwnText(BuildProfile.StartSceneKey) ?? project.StartScene);
                if (_startScene.Field("startScene", "Start Scene", "scene", ref scene))
                    group.Each(p => p.SetOwn(BuildProfile.StartSceneKey, scene));
                Gui.Tooltip("The scene the game starts with");
            }));
        }

        private static void DrawGraphics(ProfileSelection group, GameSettingsData project)
        {
            using var card = Gui.Card("##graphics", "Graphics", Icon.Effects, null, Style.Color(StyleColor.Icon));
            List<string> renderers = BuildProfile.RenderersOf(BuildSystem.Windows).Where(r => group.Profiles.All(p => BuildProfile.RenderersOf(p.System).Contains(r))).ToList();
            ProfileGui.Row(() =>
            {
                int renderer = Math.Max(renderers.IndexOf(group.Profile.Renderer), 0);
                if (ProfileGui.Combo("Renderer", ref renderer, renderers.Select(RendererLabel).ToList(), group.Mixed(p => p.Renderer)))
                    group.Each(p => p.Renderer = renderers[renderer]);
                Gui.Tooltip("Automatic takes the system's default: DX12 on Windows, Vulkan on Linux");
            });
            int software = ProfileGui.Segments("##without_gpu", "Without a GPU", i => group.Share(p => p.SoftwareRendering == (i == 1)), _withoutGPU, _withoutGPUTips);
            if (software >= 0)
                group.Each(p => p.SoftwareRendering = software == 1);
            OwnCombo(group, BuildProfile.QualityTierKey, "Quality Tier", project.RenderTier, _tiers, "Features below their minimum tier don't run");
            string resolution = PipelineRuntime.ProjectRenderScale switch { 1.0f => "full", 0.5f => "half", _ => "automatic" };
            OwnCombo(group, BuildProfile.ResolutionKey, "3D Resolution", resolution, _resolutions, "Automatic is half resolution without a graphics card");
        }

        internal static string RendererLabel(string renderer) => renderer switch
        {
            BuildProfile.DX12Renderer => "DX12",
            BuildProfile.VulkanRenderer => "Vulkan",
            _ => "Automatic",
        };

        private static void DrawTextures(ProfileSelection group)
        {
            using var card = Gui.Card("##textures", "Textures", Icon.Image, null, Style.Color(StyleColor.Icon));
            if (CompressionRow("profile", group, ProfileGui.Gutter, p => p.Compression) is { } compression)
                group.Each(p => p.Compression = compression);
            if (DownscaleRow("profile", group, ProfileGui.Gutter, p => p.Downscale) is { } scale)
                group.Each(p => p.Downscale = scale);
            ProfileGui.Note("##textures_note", "A texture with its own setting keeps it. While this profile is active, Project Settings > Rendering shows these two as well.");
        }

        // The two texture settings, also for Project Settings. They return what was picked.
        internal static ProfileCompression? CompressionRow(string id, ProfileSelection group, float gutter, Func<BuildProfile, ProfileCompression> value)
        {
            int picked = ProfileGui.NoteList("compression_" + id, "Compression", group.Mixed(value) ? -1 : (int)value(group.Profile), _compressions, Icon.Image, "The format of textures without a setting of their own", gutter);
            return picked < 0 ? null : (ProfileCompression)picked;
        }

        internal static TextureScale? DownscaleRow(string id, ProfileSelection group, float gutter, Func<BuildProfile, TextureScale> value)
        {
            int picked = ProfileGui.Segments("##downscale_" + id, "Downscale", i => group.Share(p => value(p) == (TextureScale)i), _scales, _scaleTips, "The size of textures without a setting of their own", gutter);
            return picked < 0 ? null : (TextureScale)picked;
        }

        private void DrawScripts(ProfileSelection group)
        {
            using var card = Gui.Card("##scripts", "Scripts", Icon.Script, null, Style.Color(StyleColor.Icon));
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), label = KitGui.LabelWidth(width);
            using (Gui.Horizontal(0.0f))
            {
                using (var name = Gui.Canvas("##define_label", new Vector2(label, ProfileGui.RowHeight)))
                    ProfileGui.Label(name.Draw, "Defines", width, "Symbols for #if in the scripts. The editor compiles with those of the active profile");
                if (ProfileGui.Enter("define", "Add a define, then Enter", width - label) is { } define)
                    _defineError = AddDefine(group, define);
            }
            if (_defineError is not null)
                ProfileGui.Note("##define_error", _defineError, KitGui.WarnColor);
            DrawDefines(group, width);

            List<Kit> kits = KitService.GameKits.OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (kits.Count == 0)
                return;
            ProfileGui.Note("##kits_note", group.Many ? "Kits in the games" : "Kits in the game");
            using var rows = Gui.Canvas("##kits", new Vector2(width, kits.Count * (ProfileGui.ButtonHeight + 2.0f)));
            for (int i = 0; i < kits.Count; i++)
            {
                Kit kit = kits[i];
                bool Leaves(string id) => string.Equals(id, kit.Id, StringComparison.OrdinalIgnoreCase);
                bool? included = group.Share(p => !p.ExcludedKits.Any(Leaves));
                Rect rect = Rect.FromXYWH(ProfileGui.Gutter, i * (ProfileGui.ButtonHeight + 2.0f), width - ProfileGui.Gutter, ProfileGui.ButtonHeight);
                string tip = included switch
                {
                    true => group.Many ? "Click to leave it out of these profiles' games" : "Click to leave it out of this profile's games",
                    false => "Left out. Click to include it",
                    _ => "Only in some of these profiles' games. Click to include it in all",
                };
                bool clicked = ToggleButton.Draw(rows.Draw, "##kit" + i, rect, Icon.Puzzle, null, kit.Name, kit.Version, tip, included == true, true, ToggleDot.Check).Clicked();
                if (included is null)
                    ProfileGui.HalfLit(rows.Draw, rect);
                if (clicked)
                    group.Each(p => p.ExcludedKits = included == true ? p.ExcludedKits.Append(kit.Id).ToList() : p.ExcludedKits.Where(k => !Leaves(k)).ToList());
            }
        }

        // Adds it to the profiles that don't have it. Returns why it can't be added to any, or null.
        internal static string? AddDefine(ProfileSelection group, string define)
        {
            List<BuildProfile> without = group.Profiles.Where(p => p.DefineProblem(define) is null).ToList();
            foreach (BuildProfile profile in without)
                profile.Defines = profile.Defines.Append(define).ToList();
            return without.Count == 0 ? group.Profile.DefineProblem(define) : null;
        }

        // One tag per define of any selected profile. Those only some have are outlined.
        private static void DrawDefines(ProfileSelection group, float width)
        {
            const float height = 20.0f, gap = 4.0f, cross = 16.0f;
            List<string> defines = group.Profiles.SelectMany(p => p.ScriptDefines).Distinct().ToList();
            if (defines.Count == 0)
                return;
            List<Rect> rects = new();
            using (Gui.Font(FontStyle.Mono))
            {
                float x = ProfileGui.Gutter, y = 0.0f;
                foreach (string define in defines)
                {
                    float tag = MathF.Min(Gui.MeasureText(define).x + 12.0f + cross, width - ProfileGui.Gutter);
                    if (x > ProfileGui.Gutter && x + tag > width)
                    {
                        x = ProfileGui.Gutter;
                        y += height + gap;
                    }
                    rects.Add(Rect.FromXYWH(x, y, tag, height));
                    x += tag + gap;
                }
            }
            using var canvas = Gui.Canvas("##defines", new Vector2(width, rects[^1].max.y + 2.0f));
            for (int i = 0; i < defines.Count; i++)
            {
                string define = defines[i];
                Rect rect = rects[i];
                bool given = !group.Profiles.Any(p => p.Defines.Contains(define)), all = group.Share(p => p.ScriptDefines.Contains(define)) == true;
                if (all)
                    canvas.Draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), 3.0f);
                Rect button = Rect.FromXYWH(rect.max.x - cross - 1.0f, rect.min.y + 2.0f, cross, height - 4.0f);
                Rect label = given ? rect : new Rect(rect.min, new Vector2(button.min.x, rect.max.y));
                Result tag = Gui.HitArea("##define" + i, label);
                if (given)
                    Gui.Tooltip(all ? "Always there in a development build" : "Only the development builds of these have it");
                else if (!all)
                    Gui.Tooltip("Only some of these profiles have it. Click to give it to all");
                canvas.Draw.Rect(rect, Style.Color(all ? StyleColor.Border : tag.Hovered() && !given ? StyleColor.AccentHover : StyleColor.Accent), 3.0f);
                using (Gui.Font(FontStyle.Mono))
                    canvas.Draw.Text(new Vector2(rect.min.x + 6.0f, KitGui.TextY(rect.min.y, height)), Style.Color(given || !all ? StyleColor.TextDim : StyleColor.Text), define);
                if (given)
                    continue;
                if (!all && tag.Clicked())
                    AddDefine(group, define);
                Result remove = Gui.HitArea("##undefine" + i, button);
                Gui.Tooltip(group.Many ? "Remove this define from all of them" : "Remove this define");
                Vector2 center = button.Center;
                Color32 color = Style.Color(remove.Hovered() ? StyleColor.Text : StyleColor.TextDim);
                canvas.Draw.Line(center + new Vector2(-3.0f, -3.0f), center + new Vector2(3.0f, 3.0f), color, 1.2f);
                canvas.Draw.Line(center + new Vector2(-3.0f, 3.0f), center + new Vector2(3.0f, -3.0f), color, 1.2f);
                if (remove.Clicked())
                    group.Each(p => p.Defines = p.Defines.Where(d => d != define).ToList());
            }
        }

        private void DrawPlayer(ProfileSelection group, GameSettingsData project)
        {
            BuildProfile profile = group.Profile;
            using var card = Gui.Card("##player", "Player", Icon.PlayWindow, null, Style.Color(StyleColor.Icon));
            const string titleTip = "The game's name on its window and in the file properties";
            string title = profile.OwnText(BuildProfile.WindowTitleKey) ?? project.WindowTitle;
            OwnText(group, BuildProfile.WindowTitleKey, project.WindowTitle, project.WindowTitle, () =>
            {
                if (TextRow(group, "title", "Window Title", title, p => p.OwnText(BuildProfile.WindowTitleKey) ?? project.WindowTitle, titleTip, out string changed))
                    group.Each(p => p.SetOwn(BuildProfile.WindowTitleKey, changed));
            });

            string icon = profile.OwnText(BuildProfile.IconKey) ?? project.Icon;
            string projectIcon = ProjectService.Assets?.PathOf(project.Icon) is { } path ? AssetNames.DisplayName(path) : "None";
            bool mixedIcon = group.Mixed(p => p.OwnText(BuildProfile.IconKey) ?? project.Icon);
            OwnText(group, BuildProfile.IconKey, project.Icon, projectIcon, () => ProfileGui.Row(() =>
            {
                _icon.Mixed = mixedIcon;
                if (_icon.Field("icon", "Icon", GameIcon.Kind, ref icon))
                    group.Each(p => p.SetOwn(BuildProfile.IconKey, icon));
                Gui.Tooltip(GameIcon.PickTip);
            }));
            if (!mixedIcon)
                GameIcon.DrawPreviews("##icon_sizes", icon, KitGui.LabelWidth(MathF.Max(Gui.AvailableSize.x, 160.0f)));
            if (group.Profiles.Any(p => p.System == BuildSystem.Linux))
                ProfileGui.Note("##icon_note", "On Linux the shortcut and the window have it: program files there have no icon.");

            DrawSize(group, project);
            OwnText(group, BuildProfile.StartsAsKey, project.StartsAs, GameSettingsPage.StartsAsLabels[GameSettingsPage.StartsAsIndex(project.StartsAs)], () =>
            {
                int index = ProfileGui.Segments("##starts_as", "Starts As", i => group.Share(p => GameSettingsPage.StartsAsIndex(p.OwnText(BuildProfile.StartsAsKey) ?? project.StartsAs) == i),
                    GameSettingsPage.StartsAsLabels, null, "How the game's window opens. Fullscreen covers the screen without a frame");
                if (index >= 0)
                    group.Each(p => p.SetOwn(BuildProfile.StartsAsKey, GameSettingsPage.StartsAsValues[index]));
            });
            if (TextRow(group, "version", "Version", profile.Version, p => p.Version, "Shown in the file properties and in player.log", out string version))
                group.Each(p => p.Version = version.Trim());
            DrawBuildNumber(group);
            if (Toggle("##console", Icon.Console, "Console Window with the Log", group.Share(p => p.Console), "The log is always written to player.log, next to the game") is { } console)
                group.Each(p => p.Console = console);
        }

        private static void DrawSize(ProfileSelection group, GameSettingsData project)
        {
            int WidthOf(BuildProfile p) => p.OwnNumber(BuildProfile.WindowWidthKey) ?? project.WindowWidth;
            int HeightOf(BuildProfile p) => p.OwnNumber(BuildProfile.WindowHeightKey) ?? project.WindowHeight;
            void SetSize(BuildProfile p, int width, int height)
            {
                p.SetOwn(BuildProfile.WindowWidthKey, Math.Max(width, GameSettingsPage.MinWidth));
                p.SetOwn(BuildProfile.WindowHeightKey, Math.Max(height, GameSettingsPage.MinHeight));
            }
            bool Owns(BuildProfile p) => p.Owns(BuildProfile.WindowWidthKey) || p.Owns(BuildProfile.WindowHeightKey);
            ProfileGui.Own("size", group.Share(Owns), group.Many, $"{project.WindowWidth} x {project.WindowHeight}", () => group.Each(p => SetSize(p, WidthOf(p), HeightOf(p))), () => group.Each(p =>
            {
                p.ClearOwn(BuildProfile.WindowWidthKey);
                p.ClearOwn(BuildProfile.WindowHeightKey);
            }), () => ProfileGui.Row(() =>
            {
                float width = WidthOf(group.Profile), height = HeightOf(group.Profile);
                Span<float> size = stackalloc float[2] { width, height };
                Gui.MixedValue((group.Mixed(WidthOf) ? 1u : 0u) | (group.Mixed(HeightOf) ? 2u : 0u));
                bool edited = Gui.Field("Window Size", size, new NumberFieldStyle { Flags = NumberFieldFlags.Integer, NotchTags = "W,H" });
                Gui.MixedValue(0);
                Gui.Tooltip("The game window's width and height in pixels");
                if (!edited)
                    return;
                int? newWidth = size[0] != width ? (int)MathF.Round(size[0]) : null, newHeight = size[1] != height ? (int)MathF.Round(size[1]) : null;
                group.Each(p => SetSize(p, newWidth ?? WidthOf(p), newHeight ?? HeightOf(p)));
            }));
        }

        private static void DrawBuildNumber(ProfileSelection group)
        {
            const string tip = "You set it. It is shown with the version";
            if (group.Many)
            {
                if (ProfileGui.SharedText("build" + group.Key, "Build Number", group.Profile.BuildNumber.ToString(), group.Mixed(p => p.BuildNumber), true, tip, out string typed) && int.TryParse(typed, out int shared))
                    group.Each(p => p.BuildNumber = Math.Max(shared, 0));
                return;
            }
            ProfileGui.Row(() =>
            {
                Span<float> number = stackalloc float[1] { group.Profile.BuildNumber };
                if (Gui.Field("Build Number", number, new NumberFieldStyle { Flags = NumberFieldFlags.Integer }))
                    group.Profile.BuildNumber = Math.Max((int)MathF.Round(number[0]), 0);
                Gui.Tooltip(tip);
            });
        }

        private static bool TextRow(ProfileSelection group, string id, string label, string value, Func<BuildProfile, string> valueOf, string tooltip, out string changed)
        {
            if (group.Many)
                return ProfileGui.SharedText(id + group.Key, label, value, group.Mixed(valueOf), false, tooltip, out changed);
            string typed = value;
            bool edited = false;
            ProfileGui.Row(() =>
            {
                edited = ProfileGui.Text(id + group.Key, label, value, out typed);
                Gui.Tooltip(tooltip);
            });
            changed = typed;
            return edited;
        }

        private static void DrawAfter(ProfileSelection group)
        {
            using var card = Gui.Card("##after", "After the Build", Icon.Pin, null, Style.Color(StyleColor.Icon));
            if (Toggle("##show_folder", Icon.FolderOpen, "Show the Folder", group.Share(p => p.ShowFolder), "Opens the game's folder after a build in the editor") is { } show)
                group.Each(p => p.ShowFolder = show);
            List<BuildProfile> linux = group.Profiles.Where(p => p.System == BuildSystem.Linux).ToList();
            if (linux.Count == 0)
                return;
            int with = linux.Count(p => p.Shortcut);
            if (Toggle("##shortcut", Icon.Link, "Shortcut", with == linux.Count ? true : with == 0 ? false : null, "A shortcut to double-click, next to a Linux game") is { } shortcut)
                linux.ForEach(p => p.Shortcut = shortcut);
        }

        // on is null when only some profiles have it. Returns what a click changes it to.
        private static bool? Toggle(string id, Icon icon, string label, bool? on, string tooltip)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using var canvas = Gui.Canvas(id, new Vector2(width, ProfileGui.ButtonHeight));
            Rect rect = Rect.FromXYWH(ProfileGui.Gutter, 0.0f, width - ProfileGui.Gutter, ProfileGui.ButtonHeight);
            bool clicked = ToggleButton.Draw(canvas.Draw, id + "_button", rect, icon, null, label, null, tooltip, on == true, true, ToggleDot.Check).Clicked();
            if (on is null)
                ProfileGui.HalfLit(canvas.Draw, rect);
            return clicked ? on != true : null;
        }

        private static void OwnText(ProfileSelection group, string key, string projectValue, string shown, Action draw) =>
            ProfileGui.Own(key, group.Share(p => p.Owns(key)), group.Many, shown, () => group.Each(p =>
            {
                if (!p.Owns(key))
                    p.SetOwn(key, projectValue);
            }), () => group.Each(p => p.ClearOwn(key)), draw);

        private static void OwnCombo(ProfileSelection group, string key, string label, string projectValue, string[] values, string tooltip)
        {
            int IndexOf(BuildProfile? p) => Math.Max(Array.FindIndex(values, v => v.Equals(p?.OwnText(key) ?? projectValue, StringComparison.OrdinalIgnoreCase)), 0);
            OwnText(group, key, projectValue, values[IndexOf(null)], () => ProfileGui.Row(() =>
            {
                int index = IndexOf(group.Profile);
                if (ProfileGui.Combo(label, ref index, values, group.Mixed(IndexOf)))
                    group.Each(p => p.SetOwn(key, values[index].ToLowerInvariant()));
                Gui.Tooltip(tooltip);
            }));
        }
    }
}
