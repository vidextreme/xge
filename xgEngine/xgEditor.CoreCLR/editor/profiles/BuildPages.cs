// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The middle of the Build Profiles panel: the running build, a summary and the checks; what the last build contained; and
    // every build so far.
    internal static class BuildPages
    {
        private const float RowHeight = 20.0f;

        private static readonly (BuildFileKind Kind, string Label, Color32 Color)[] _kinds =
        {
            (BuildFileKind.Textures, "Textures", new Color32(63, 167, 160, 255)),
            (BuildFileKind.Data, "Other game data", new Color32(85, 133, 208, 255)),
            (BuildFileKind.Scripts, "Scripts (native code)", new Color32(106, 154, 72, 255)),
            (BuildFileKind.Kits, "Kits", new Color32(80, 196, 182, 255)),
            (BuildFileKind.Engine, "Engine", new Color32(217, 138, 58, 255)),
            (BuildFileKind.BuiltIn, "Built-in assets", new Color32(154, 140, 230, 255)),
            (BuildFileKind.Libraries, "Libraries and licences", new Color32(140, 140, 140, 255)),
            (BuildFileKind.Symbols, "Debug symbols", new Color32(196, 74, 74, 255)),
        };

        // ------------------------------------------------------------
        // Overview
        // ------------------------------------------------------------

        public static string CancelTip => BuildBatch.IsRunning ? "Stop this build. The others go on, and the folder keeps the game it has" : "Stop the build. The folder keeps the game it has";

        public static void Overview(ProjectInfo project, BuildProfileStore store, BuildProfileStore.Entry entry, IReadOnlyList<BuildCheck> checks, Action<ProfilePage> show)
        {
            if (BuildBatch.IsRunning)
                DrawBatch();
            if ((GameBuilder.BuildOf(entry.Profile) ?? (BuildBatch.IsRunning ? null : GameBuilder.Builds.FirstOrDefault())) is { } build)
                DrawProgress(build);
            DrawSummary(project, store, entry);
            DrawChecks(checks.Select(c => (string.Empty, c, show)).ToList());
        }

        // Several profiles: a row for each and what is wrong with any of them. show opens one, on a page of its settings.
        public static void Overview(BuildProfileStore store, ProfileSelection group, Func<BuildProfileStore.Entry, IReadOnlyList<BuildCheck>> checksOf, Action<BuildProfileStore.Entry, ProfilePage?> show)
        {
            if (BuildBatch.IsRunning)
                DrawBatch();
            else if (GameBuilder.Builds.FirstOrDefault() is { } build)
                DrawProgress(build);
            DrawSelected(store, group, checksOf, show);
            List<(string, BuildCheck, Action<ProfilePage>)> checks = group.Entries.SelectMany(e => checksOf(e).Where(c => c.Level != CheckLevel.Ok).Select(c => (Entry: e, Check: c)))
                .GroupBy(c => (c.Check.Level, c.Check.Text)).OrderBy(g => g.Key.Level)
                .Select(g => ((g.Count() == group.Entries.Count ? "All" : string.Join(", ", g.Select(c => c.Entry.Profile.Name))) + ": ", g.First().Check,
                    (Action<ProfilePage>)(page => show(g.First().Entry, page)))).ToList();
            if (checks.Count == 0)
                checks.Add((string.Empty, new BuildCheck(CheckLevel.Ok, "All of them are ready to build"), _ => { }));
            DrawChecks(checks);
        }

        private static void DrawSelected(BuildProfileStore store, ProfileSelection group, Func<BuildProfileStore.Entry, IReadOnlyList<BuildCheck>> checksOf, Action<BuildProfileStore.Entry, ProfilePage?> show)
        {
            using var card = Gui.Card("##selected", $"{group.Entries.Count} Profiles Selected", Icon.Cards, null, Style.Color(StyleColor.Icon));
            string projectIcon = ProjectService.Current is { } project ? GameSettingsPage.Load(project.Root).Icon : string.Empty;
            float width = MathF.Max(Gui.AvailableSize.x, 300.0f), each = width - 44.0f;
            float[] columns = { 44.0f, 44.0f + each * 0.28f, 44.0f + each * 0.40f, 44.0f + each * 0.55f, 44.0f + each * 0.68f };
            using var canvas = Gui.Canvas("##selected_rows", new Vector2(width, (group.Entries.Count + 1) * RowHeight));
            Header(canvas.Draw, width, columns, "Profile", "System", "Build", "Version", "Folder");
            for (int i = 0; i < group.Entries.Count; i++)
            {
                BuildProfileStore.Entry entry = group.Entries[i];
                BuildProfile profile = entry.Profile;
                Rect row = Rect.FromXYWH(0.0f, (i + 1) * RowHeight, width, RowHeight);
                float y = row.min.y, middle = row.Center.y;
                Result hit = Gui.HitArea("##selected" + i, row);
                Gui.Tooltip($"{store.FolderOf(entry)}\nClick to show only {profile.Name}");
                ProfileGui.Stripe(canvas.Draw, row, i);
                if (hit.Hovered())
                    canvas.Draw.RectFilled(row, new Color32(255, 255, 255, 10));
                ProfileGui.LevelIcon(canvas.Draw, checksOf(entry) is { Count: > 0 } checks ? checks[0].Level : CheckLevel.Ok, new Vector2(10.0f, middle));
                Rect picture = Rect.FromXYWH(22.0f, MathF.Round(middle) - 8.0f, 16.0f, 16.0f);
                if (GameIcon.Preview(profile.OwnText(BuildProfile.IconKey) ?? projectIcon, 16) is { } icon)
                    canvas.Draw.Image(icon, picture);
                else
                    ProfileGui.SystemIcon(canvas.Draw, profile.System, picture.Center, 13.0f, ProfileGui.Blue);
                Cells(canvas.Draw, y, columns, width, Style.Color(StyleColor.Text), profile.Name, BuildProfile.SystemName(profile.System), ProfileGui.BuildName(profile.Development),
                    $"{profile.Version} #{profile.BuildNumber}", store.FolderOf(entry));
                if (entry.HasChanges)
                    KitGui.Dot(canvas.Draw, new Vector2(MathF.Min(columns[0] + Gui.MeasureText(profile.Name).x + 8.0f, columns[1] - 8.0f), middle), KitGui.WarnColor, 3.0f);
                if (hit.Clicked())
                    show(entry, null);
            }
        }

        // A row per profile of the batch, each with its own Cancel.
        private static void DrawBatch()
        {
            using var card = Gui.Card("##batch", $"Batch Build ({BuildBatch.Done} done)", Icon.Component, null, Style.Color(StyleColor.AccentHover));
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), row = ProfileGui.ButtonHeight + 2.0f;
            BuildProfile? cancel = null;
            using (var canvas = Gui.Canvas("##batch_rows", new Vector2(width, BuildBatch.Items.Count * row)))
            {
                Painter draw = canvas.Draw;
                float names = MathF.Min(BuildBatch.Items.Max(i => Gui.MeasureText(i.Profile.Name).x) + 12.0f, width * 0.45f), left = 24.0f + names, right = width - ProfileGui.ButtonHeight - 8.0f;
                for (int i = 0; i < BuildBatch.Items.Count; i++)
                {
                    BatchItem item = BuildBatch.Items[i];
                    float y = i * row;
                    Vector2 center = new(10.0f, y + row * 0.5f);
                    ProfileGui.Stripe(draw, Rect.FromXYWH(0.0f, y, width, row), i);
                    draw.PushClip(Rect.FromXYWH(24.0f, y, names - 6.0f, row));
                    draw.Text(new Vector2(24.0f, KitGui.TextY(y, row)), Style.Color(StyleColor.Text), item.Profile.Name);
                    draw.PopClip();
                    if (item.State == BatchState.Building && GameBuilder.BuildOf(item.Profile) is { } build)
                    {
                        draw.CircleFilled(center, 4.0f, Style.Color(StyleColor.AccentHover));
                        if (build.IsWaiting)
                            draw.Text(new Vector2(left, KitGui.TextY(y, row)), Style.Color(StyleColor.TextDim), build.StepLabel);
                        else
                            DrawBar(draw, build.Progress, left, right, y, row);
                    }
                    else
                    {
                        if (item.State == BatchState.Queued)
                            draw.Circle(center, 4.0f, Style.Color(StyleColor.TextDim));
                        else
                            ProfileGui.LevelIcon(draw, item.State switch { BatchState.Built => CheckLevel.Ok, BatchState.Failed => CheckLevel.Error, _ => CheckLevel.Warning }, center);
                        draw.Text(new Vector2(left, KitGui.TextY(y, row)), Style.Color(StyleColor.TextDim), item.State == BatchState.Failed ? "Not built" : item.State.ToString());
                    }
                    if (item.State <= BatchState.Building && ToggleButton.Draw(draw, "##cancel_" + item.Profile.Guid, Rect.FromXYWH(width - ProfileGui.ButtonHeight - 2.0f, y + 1.0f, ProfileGui.ButtonHeight, ProfileGui.ButtonHeight),
                        Icon.WinClose, null, null, null, $"Stop building {item.Profile.Name}. The others go on", false, true, ToggleDot.None).Clicked())
                        cancel = item.Profile;
                }
            }
            if (cancel is not null)
                BuildBatch.Cancel(cancel);
        }

        // A bar with its percentage, from left to right.
        private static void DrawBar(Painter draw, float progress, float left, float right, float y, float height)
        {
            string percent = $"{progress * 100.0f:0}%";
            float bar = MathF.Max(right - left - 44.0f, 0.0f), top = y + (height - 6.0f) * 0.5f;
            draw.RectFilled(Rect.FromXYWH(left, top, bar, 6.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            if (progress > 0.0f)
                draw.RectFilled(Rect.FromXYWH(left, top, MathF.Max(bar * progress, 6.0f), 6.0f), Style.Color(StyleColor.Accent), 3.0f);
            draw.Text(new Vector2(right - 6.0f - Gui.MeasureText(percent).x, KitGui.TextY(y, height)), Style.Color(StyleColor.TextDim), percent);
        }

        private static void DrawProgress(GameBuild build)
        {
            using var card = Gui.Card("##building", $"Building {build.Name}", Icon.Component, null, Style.Color(StyleColor.AccentHover));
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            using (var canvas = Gui.Canvas("##progress", new Vector2(width, ProfileGui.ButtonHeight + 2.0f)))
            {
                DrawBar(canvas.Draw, build.Progress, 0.0f, width - 80.0f, 0.0f, ProfileGui.ButtonHeight);
                if (ToggleButton.Draw(canvas.Draw, "##cancel", Rect.FromXYWH(width - 80.0f, 0.0f, 80.0f, ProfileGui.ButtonHeight), Icon.None, null, "Cancel", null, CancelTip, false, true, ToggleDot.None).Clicked())
                    build.Cancel();
            }
            using var steps = Gui.Canvas("##steps", new Vector2(width, GameBuilder.StepLabels.Length * RowHeight));
            for (int i = 0; i < GameBuilder.StepLabels.Length; i++)
            {
                double? seconds = build.SecondsOf((GameBuildStep)i, out bool running);
                float y = i * RowHeight;
                Vector2 center = new(8.0f, y + RowHeight * 0.5f);
                ProfileGui.Stripe(steps.Draw, Rect.FromXYWH(0.0f, y, width, RowHeight), i);
                if (seconds is null)
                    steps.Draw.Circle(center, 4.0f, Style.Color(StyleColor.TextDim));
                else if (running)
                    steps.Draw.CircleFilled(center, 4.0f, Style.Color(StyleColor.AccentHover));
                else
                    ProfileGui.LevelIcon(steps.Draw, CheckLevel.Ok, center);
                steps.Draw.Text(new Vector2(22.0f, KitGui.TextY(y, RowHeight)), Style.Color(seconds is null ? StyleColor.TextDim : StyleColor.Text), GameBuilder.StepLabels[i]);
                if (seconds is not { } time)
                    continue;
                string text = $"{time:0} s";
                steps.Draw.Text(new Vector2(width - Gui.MeasureText(text).x - 4.0f, KitGui.TextY(y, RowHeight)), Style.Color(StyleColor.TextDim), text);
            }
        }

        // What the profile makes of textures without a setting of their own.
        internal static string TextureText(BuildProfile profile) => (profile.Compression == ProfileCompression.Uncompressed ? "Uncompressed" : "BC") + profile.Downscale switch
        {
            TextureScale.Half => ", half size",
            TextureScale.Quarter => ", quarter size",
            _ => ", full size",
        };

        private static void DrawSummary(ProjectInfo project, BuildProfileStore store, BuildProfileStore.Entry entry)
        {
            BuildProfile profile = entry.Profile;
            GameSettingsData settings = GameSettingsBuilder.Collect(project, profile);
            string scene = ProjectService.Assets?.PathOf(settings.StartScene) is { } path ? AssetNames.DisplayName(path) : "None";
            string tier = settings.RenderTier.Length > 0 ? char.ToUpperInvariant(settings.RenderTier[0]) + settings.RenderTier[1..] : "High";
            string renderer = BuildProfiles.RendererOf(profile).Replace("xgRenderer", string.Empty);
            List<(string, string)> facts = new()
            {
                ("Game", $"{settings.WindowTitle}  {profile.Version} #{profile.BuildNumber}"),
                ("System", BuildProfile.SystemName(profile.System)),
                ("Starts with", scene),
                ("Build", ProfileGui.BuildName(profile.Development)),
                ("Graphics", $"{(renderer.Length > 0 ? renderer : "None")}, {tier}"),
                ("Without a GPU", profile.SoftwareRendering ? profile.RendererModule == "xgRendererDX12" ? "Draws with the processor" : "If a driver is installed" : "Not possible"),
                ("Textures", TextureText(profile)),
                ("Window", settings.StartsAs == GameSettingsFile.StartsAsFullscreen ? "Fullscreen" : $"{settings.WindowWidth} x {settings.WindowHeight}{(settings.StartsAs == GameSettingsFile.StartsAsMaximised ? ", maximised" : string.Empty)}"),
            };
            if (BuildProfiles.HistoryOf(profile).FirstOrDefault(r => r.Built) is { } last)
                facts.Add(("Last size", ProfileGui.Megabytes(last.Size)));

            using var card = Gui.Card("##summary", "Summary", Icon.Info, null, Style.Color(StyleColor.Icon));
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            int columns = width >= 420.0f ? 2 : 1;
            float each = width / columns, labels = MathF.Max(facts.Max(f => Gui.MeasureText(f.Item1).x) + 12.0f, 84.0f);
            using var canvas = Gui.Canvas("##facts", new Vector2(width, (facts.Count + columns - 1) / columns * RowHeight));
            for (int i = 0; i < facts.Count; i += columns)
                ProfileGui.Stripe(canvas.Draw, Rect.FromXYWH(0.0f, i / columns * RowHeight, width, RowHeight), i / columns);
            for (int i = 0; i < facts.Count; i++)
            {
                (string label, string value) = facts[i];
                Rect cell = Rect.FromXYWH(i % columns * each, i / columns * RowHeight, each - 8.0f, RowHeight);
                float y = KitGui.TextY(cell.min.y, RowHeight);
                canvas.Draw.PushClip(cell);
                canvas.Draw.Text(new Vector2(cell.min.x + 4.0f, y), Style.Color(StyleColor.TextDim), label);
                canvas.Draw.Text(new Vector2(cell.min.x + labels, y), Style.Color(StyleColor.Text), value);
                canvas.Draw.PopClip();
            }
        }

        // Of starts the text with whose check it is, or is empty.
        private static void DrawChecks(IReadOnlyList<(string Of, BuildCheck Check, Action<ProfilePage> Show)> checks)
        {
            using var card = Gui.Card("##checks", "Checks", Icon.Filter, null, Style.Color(StyleColor.Icon));
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), line = Gui.MeasureText("Ag").y;
            for (int i = 0; i < checks.Count; i++)
            {
                (string of, BuildCheck check, Action<ProfilePage> show) = checks[i];
                string? fix = check.FixLabel ?? (check.Level != CheckLevel.Ok && check.Page is { } page ? page == ProfilePage.After ? "After" : page.ToString() : null);
                float button = fix is null ? 0.0f : MathF.Max(ToggleButton.Measure(fix, null, false), 64.0f);
                string[] lines = ProfileGui.Wrap(of + check.Text, width - 22.0f - (button > 0.0f ? button + 8.0f : 0.0f));
                float height = MathF.Max(lines.Length * line + 6.0f, fix is null ? RowHeight : ProfileGui.ButtonHeight + 2.0f);
                using var row = Gui.Canvas("##check" + i, new Vector2(width, height));
                ProfileGui.Stripe(row.Draw, Rect.FromXYWH(0.0f, 0.0f, width, height), i);
                ProfileGui.LevelIcon(row.Draw, check.Level, new Vector2(8.0f, 3.0f + line * 0.5f + (lines.Length == 1 ? (height - line - 6.0f) * 0.5f : 0.0f)));
                float y = MathF.Round((height - lines.Length * line) * 0.5f);
                foreach (string text in lines)
                {
                    row.Draw.Text(new Vector2(22.0f, y), Style.Color(StyleColor.Text), text);
                    y += line;
                }
                if (fix is null || !ToggleButton.Draw(row.Draw, "##fix", Rect.FromXYWH(width - button, MathF.Round((height - ProfileGui.ButtonHeight) * 0.5f), button, ProfileGui.ButtonHeight), Icon.None, null, fix, null, null,
                    false, true, ToggleDot.None).Clicked())
                    continue;
                if (check.Fix is not null)
                    check.Fix();
                else if (check.Page is { } target)
                    show(target);
            }
        }

        // ------------------------------------------------------------
        // Last Build
        // ------------------------------------------------------------

        public static void LastBuild(BuildProfile profile)
        {
            IReadOnlyList<BuildRecord> history = BuildProfiles.HistoryOf(profile);
            if (history.Count == 0)
            {
                using var none = Gui.Card("##last", "Last Build", Icon.Clock, null, Style.Color(StyleColor.Icon));
                Gui.Label("This profile hasn't been built yet.");
                return;
            }
            BuildRecord last = history[0];
            if (!last.Built)
                DrawFailed(last);
            if (history.FirstOrDefault(r => r.Built) is { } built)
                DrawBuilt(built, last.Built ? "Last Build" : "The Build Before It");
        }

        private static void DrawFailed(BuildRecord record)
        {
            using var card = Gui.Card("##failed", "Last Build Failed", Icon.Error, null, KitGui.ErrorText);
            ProfileGui.Note("##problem", record.Problem, Style.Color(StyleColor.Text));
            ProfileGui.Note("##failed_when", $"{record.Version} #{record.BuildNumber}, {ProfileGui.BuildName(record.Development)}, {ProfileGui.When(record.Time)}. The Console has the details.");
        }

        private static void DrawBuilt(BuildRecord record, string title)
        {
            using (Gui.Card("##last", title, Icon.Clock, null, KitGui.OkColor))
            {
                float width = MathF.Max(Gui.AvailableSize.x, 200.0f);
                using var canvas = Gui.Canvas("##built", new Vector2(width, ProfileGui.ButtonHeight));
                bool there = File.Exists(GameBuilder.ProgramOf(record.Folder));
                float folder = ToggleButton.Measure("Show Folder", null, false), run = ToggleButton.Measure("Run", null, false);
                float x = width - folder - run - 4.0f;
                canvas.Draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, x - 8.0f, ProfileGui.ButtonHeight));
                canvas.Draw.Text(new Vector2(4.0f, KitGui.TextY(0.0f, ProfileGui.ButtonHeight)), Style.Color(StyleColor.Text),
                    $"{record.Version} #{record.BuildNumber}  {ProfileGui.BuildName(record.Development)}, {ProfileGui.When(record.Time)}, {record.Seconds:0} s, {ProfileGui.Megabytes(record.Size)}");
                canvas.Draw.PopClip();
                if (ToggleButton.Draw(canvas.Draw, "##run", Rect.FromXYWH(x, 0.0f, run, ProfileGui.ButtonHeight), Icon.Play, ProfileGui.Green, "Run", null, there ? "Start the game" : $"The game isn't in {record.Folder} anymore", false, there, ToggleDot.None).Clicked() && there)
                    GameBuilder.Run(record.Folder);
                if (ToggleButton.Draw(canvas.Draw, "##folder", Rect.FromXYWH(x + run + 4.0f, 0.0f, folder, ProfileGui.ButtonHeight), Icon.FolderOpen, null, "Show Folder", null, record.Folder, false, there, ToggleDot.None).Clicked() && there)
                    FileManager.OpenFolder(record.Folder);
            }
            DrawSizes(record);
            if (record.LargestFiles.Count > 0)
                DrawLargest(record);
        }

        private static void DrawSizes(BuildRecord record)
        {
            using var card = Gui.Card("##sizes", "What's in It", Icon.Stats, null, Style.Color(StyleColor.Icon));
            List<(string Label, long Size, Color32 Color)> rows = record.Sizes.OrderByDescending(s => s.Value)
                .Select(s => (_kinds.First(k => k.Kind == s.Key).Label, s.Value, _kinds.First(k => k.Kind == s.Key).Color)).ToList();
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f), label = MathF.Min(150.0f, width * 0.45f), number = 66.0f;
            long most = Math.Max(rows.Count > 0 ? rows[0].Size : 0, 1);
            using var canvas = Gui.Canvas("##bars", new Vector2(width, rows.Count * RowHeight));
            for (int i = 0; i < rows.Count; i++)
            {
                float y = i * RowHeight;
                ProfileGui.Stripe(canvas.Draw, Rect.FromXYWH(0.0f, y, width, RowHeight), i);
                canvas.Draw.Text(new Vector2(4.0f, KitGui.TextY(y, RowHeight)), Style.Color(StyleColor.Text), rows[i].Label);
                canvas.Draw.RectFilled(Rect.FromXYWH(label, y + 6.0f, MathF.Max((width - label - number) * rows[i].Size / most, 2.0f), 8.0f), rows[i].Color, 2.0f);
                string size = ProfileGui.Megabytes(rows[i].Size);
                canvas.Draw.Text(new Vector2(width - Gui.MeasureText(size).x - 2.0f, KitGui.TextY(y, RowHeight)), Style.Color(StyleColor.TextDim), size);
            }
        }

        private static void DrawLargest(BuildRecord record)
        {
            using var card = Gui.Card("##largest", "Largest Files", Icon.File, null, Style.Color(StyleColor.Icon));
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f);
            float[] columns = { 4.0f, MathF.Round(width * 0.5f), width - 66.0f };
            using var canvas = Gui.Canvas("##files", new Vector2(width, (record.LargestFiles.Count + 1) * RowHeight));
            Header(canvas.Draw, width, columns, "File", "From", "Size");
            for (int i = 0; i < record.LargestFiles.Count; i++)
            {
                BuildFileInfo file = record.LargestFiles[i];
                ProfileGui.Stripe(canvas.Draw, Rect.FromXYWH(0.0f, (i + 1) * RowHeight, width, RowHeight), i);
                string from = file.From.Length > 0 ? file.From : _kinds.First(k => k.Kind == file.Kind).Label;
                Cells(canvas.Draw, (i + 1) * RowHeight, columns, width, Style.Color(StyleColor.Text), file.From.Length > 0 ? AssetNames.DisplayName(file.From) : file.File, from, ProfileGui.Megabytes(file.Size));
                Gui.HitArea("##file" + i, Rect.FromXYWH(0.0f, (i + 1) * RowHeight, width, RowHeight));
                Gui.Tooltip(file.File);
            }
        }

        // ------------------------------------------------------------
        // History
        // ------------------------------------------------------------

        public static void History(BuildProfileStore store, Action<BuildProfileStore.Entry> select)
        {
            using var card = Gui.Card("##history", "History", Icon.Clock, null, Style.Color(StyleColor.Icon));
            List<(BuildProfileStore.Entry Entry, BuildRecord Record)> builds = store.Entries.SelectMany(e => BuildProfiles.HistoryOf(e.Profile).Select(r => (e, r))).OrderByDescending(b => b.r.Time).ToList();
            if (builds.Count == 0)
            {
                Gui.Label("Nothing has been built yet.");
                return;
            }
            float width = MathF.Max(Gui.AvailableSize.x, 300.0f);
            float[] columns = { 22.0f, 22.0f + width * 0.15f, 22.0f + width * 0.40f, width * 0.62f + 10.0f, width - 112.0f, width - 66.0f };
            using var canvas = Gui.Canvas("##builds", new Vector2(width, (builds.Count + 1) * RowHeight));
            Header(canvas.Draw, width, columns, "Version", "Profile", "When", "Build", "Time", "Size");
            for (int i = 0; i < builds.Count; i++)
            {
                (BuildProfileStore.Entry entry, BuildRecord record) = builds[i];
                float y = (i + 1) * RowHeight;
                Rect row = Rect.FromXYWH(0.0f, y, width, RowHeight);
                if (!Gui.IsVisible(row))
                    continue;
                Result hit = Gui.HitArea("##build" + i, row);
                ProfileGui.Stripe(canvas.Draw, row, i);
                if (record.Problem.Length > 0)
                    Gui.Tooltip(record.Problem);
                if (hit.Hovered())
                    canvas.Draw.RectFilled(row, new Color32(255, 255, 255, 10));
                ProfileGui.LevelIcon(canvas.Draw, record.Built ? CheckLevel.Ok : CheckLevel.Error, new Vector2(10.0f, y + RowHeight * 0.5f));
                Cells(canvas.Draw, y, columns, width, Style.Color(StyleColor.Text), $"{record.Version} #{record.BuildNumber}", entry.Profile.Name, ProfileGui.When(record.Time), ProfileGui.BuildName(record.Development),
                    record.Built ? $"{record.Seconds:0} s" : "-", record.Built ? ProfileGui.Megabytes(record.Size) : "Failed");
                if (hit.Clicked())
                    select(entry);
            }
        }

        private static void Header(Painter draw, float width, float[] columns, params ReadOnlySpan<string> texts)
        {
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.PanelHeaderBg));
            Cells(draw, 0.0f, columns, width, Style.Color(StyleColor.TextDim), texts);
        }

        private static void Cells(Painter draw, float y, float[] columns, float width, Color32 color, params ReadOnlySpan<string> texts)
        {
            for (int i = 0; i < texts.Length; i++)
            {
                float right = i + 1 < columns.Length ? columns[i + 1] - 6.0f : width;
                draw.PushClip(new Rect(new Vector2(columns[i], y), new Vector2(right, y + RowHeight)));
                draw.Text(new Vector2(columns[i], KitGui.TextY(y, RowHeight)), color, texts[i]);
                draw.PopClip();
            }
        }
    }
}
