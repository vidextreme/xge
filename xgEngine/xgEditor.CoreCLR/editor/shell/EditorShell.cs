// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The content of the editor shell's bars: the toolbar (project, play controls, script build, layout) and the status
    // bar (latest log line, which focuses the Console when clicked, the background task chip and the engine version).
    // Hovering the task chip opens a panel above it with one card per task (progress bar, stage, cancel).
    internal static class EditorShell
    {
        private const float ButtonHeight = 20.0f;
        private const float ButtonGap = 4.0f;
        private const float CapsuleHeight = 28.0f;
        private const float ButtonTop = (CapsuleHeight - ButtonHeight) * 0.5f;
        private const float TimerFontSize = 15.0f;
        private const float CapsulePad = 2.0f;
        private const float RoundSize = 24.0f;
        private const float PillGap = 4.0f;
        private const float StepWidth = 30.0f;
        private const float IconPillWidth = 26.0f;
        private const float ChevronWidth = 14.0f;
        private const float ChevronRounding = 7.0f;
        private const float PlayArrowWidth = 18.0f;
        private const float ExpandSeconds = 0.14f;
        private const float StandaloneWidth = IconPillWidth + 1.0f + ChevronWidth;
        private const float TaskBarWidth = 90.0f;
        private const float TaskPanelWidth = 330.0f;
        private const float TaskHeaderHeight = 28.0f;
        private const float TaskCardHeight = 50.0f;
        private const float TaskBodyMaxHeight = 200.0f;
        private const long TaskPanelGraceMilliseconds = 250;

        private static long _taskPanelUntil;
        private const float StatusGap = 12.0f;
        private const float MessageMinWidth = 140.0f;
        private const float TaskChipRoom = 210.0f;
        private static readonly bool _taskPanelPinned = Environment.GetEnvironmentVariable("XG_UI_TEST_TASKS_OPEN") == "1";

        private static string? _versionText;
        private static int _openLayoutFrames = Environment.GetEnvironmentVariable("XG_UI_TEST_SHELL_LAYOUT") == "1" ? 30 : 0;

        public static void Install()
        {
            ImUI.SetShellBar(ShellBar.Toolbar, DrawToolbar);
            ImUI.SetShellBar(ShellBar.StatusBar, DrawStatusBar);
            BuildProfileCommands.UpdateMenu();
            AboutDialog.Install();
        }

        // "/ <scene>" after the project name, with an amber dot while the active scene has unsaved changes.
        private static void DrawSceneName()
        {
            if (SceneManager.Active is not EditorScene scene)
                return;
            BarLabel("##scene_name", "/ " + scene.Name);
            Gui.Tooltip(scene.Path ?? "Not saved to a file yet (File > Save Scene)");
            if (scene.IsDirty)
            {
                using (var dot = Gui.Canvas("##scene_dirty", new Vector2(8.0f, CapsuleHeight)))
                    dot.Draw.CircleFilled(new Vector2(4.0f, CapsuleHeight * 0.5f), 3.5f, Style.Color(StyleColor.IconWarning));
                Gui.Tooltip("Unsaved scene changes");
            }
        }

        private static void BarLabel(string id, string text)
        {
            Vector2 size = Gui.MeasureText(text);
            using var canvas = Gui.Canvas(id, new Vector2(MathF.Ceiling(size.x), CapsuleHeight));
            canvas.Draw.Text(new Vector2(0.0f, MathF.Round((CapsuleHeight - size.y) * 0.5f)), Style.Color(StyleColor.Text), text);
        }

        private static void DrawToolbar()
        {
            ProjectInfo? project = ProjectService.Current;
            float full = Gui.AvailableSize.x;
            BarLabel("##project_name", project?.Name ?? "No project");
            float left = Gui.ItemRect.min.x;
            DrawSceneName();
            GameView.OnGUI();
            float capsuleWidth = PlayCapsuleWidth();
            float used = Gui.ItemRect.max.x - left + ButtonGap;
            Gui.Space(MathF.Max(MathF.Floor((full - CollapsedCapsuleWidth) * 0.5f - used), 0.0f));
            DrawPlayCapsule(capsuleWidth);
            Rect chevron = Gui.ItemRect;
            ShortcutsSettingsPage.TickTestHook();
            ToolsPanel.KeepCurrent();
            PanelCommands.TrackFocus();
            Subsystem.Get<xg.editor.Tools>()?.Shortcuts.Poll();
            Subsystem.Get<xg.editor.UndoSystem>()?.SampleInput();
            RenameDialog.OnGUI();
            ProjectSettingsDialog.OnGUI();
            CreateDialog.OnGUI();
            CreateScriptDialog.OnGUI();
            SaveAsDialog.OnGUI();
            ExitGuard.OnGUI();
            ConfirmDialog.OnGUI();
            AboutDialog.OnGUI();
            SceneDialogs.OnGUI();
            DragPayload.UpdateMouse();
            DragGhost.OnGUI();
            float buildWidth = ToggleButton.Measure("Build Scripts", null, false);
            float layoutWidth = ToggleButton.Measure("Layout", null, false);
            float settingsWidth = ButtonHeight + 4.0f;
            float actionsWidth = settingsWidth + ButtonGap + buildWidth + ButtonGap + layoutWidth;
            if (BuildProfiles.Current is not null)
                actionsWidth += BuildProfilePicker.Width + ButtonGap;
            Gui.Space(MathF.Max(left + full - actionsWidth - (chevron.max.x + CapsulePad) - ButtonGap, 0.0f));
            bool openLayout;
            BuildProfilePicker.OnGUI(CapsuleHeight, ButtonTop, ButtonHeight);
            using (var gear = Gui.Canvas("##shell_settings", new Vector2(settingsWidth, CapsuleHeight)))
            {
                if (ToggleButton.Draw(gear.Draw, "##settings", Rect.FromXYWH(0.0f, ButtonTop, settingsWidth, ButtonHeight), Icon.Settings, null, null, null,
                    project is null ? "Open a project first" : "Project settings", false, project is not null, ToggleDot.None).Clicked())
                    ProjectSettingsDialog.Open();
            }
            using (var canvas = Gui.Canvas("##shell_actions", new Vector2(buildWidth + ButtonGap + layoutWidth, CapsuleHeight)))
            {
                Painter draw = canvas.Draw;
                bool building = ProjectService.IsBuilding;
                string? buildTip = project is null ? "Open a project first" : building ? "Building..." : "Build the project's scripts";
                if (ToggleButton.Draw(draw, "##build", Rect.FromXYWH(0.0f, ButtonTop, buildWidth, ButtonHeight), Icon.Script, null, "Build Scripts", null,
                    buildTip, false, project is not null && !building, ToggleDot.None).Clicked())
                    _ = ProjectService.BuildScripts();
                openLayout = ToggleButton.Draw(draw, "##layout", Rect.FromXYWH(buildWidth + ButtonGap, ButtonTop, layoutWidth, ButtonHeight), Icon.View, null, "Layout", null,
                    "Window layout", false, true, ToggleDot.None).Clicked();
            }
            Rect actions = Gui.ItemRect;
            if (_openLayoutFrames > 0 && --_openLayoutFrames == 0)
                openLayout = true;
            if (openLayout)
                LayoutMenu.Open();

            GameViewMenu.Arrow.OnGUI(new Vector2(chevron.max.x - CollapsedCapsuleWidth + CapsulePad * 2.0f, chevron.max.y + CapsulePad + 3.0f));
            StandaloneMenu.Arrow.OnGUI(new Vector2(chevron.max.x - StandaloneWidth, chevron.max.y + CapsulePad + 3.0f));

            LayoutMenu.OnGUI(new Vector2(actions.max.x - ContextMenu.Width, actions.max.y - ButtonTop + 3.0f));
        }

        // How far the capsule is open for play mode (0..1), and the timer it shows while it closes.
        private static float _capsuleOpen;
        private static string _capsuleTimer = string.Empty;

        private const float CollapsedCapsuleWidth = CapsulePad + RoundSize + 1.0f + PlayArrowWidth + PillGap + StandaloneWidth + CapsulePad;

        private static float PlayCapsuleWidth()
        {
            bool session = PlayMode.State != PlayState.Edit;
            _capsuleOpen = UIAnimation.Step(_capsuleOpen, session, ExpandSeconds, PlayMode.FrameSeconds);
            if (session)
                _capsuleTimer = PlayMode.TimerText;
            if (_capsuleOpen <= 0.0f)
                return CollapsedCapsuleWidth;
            float timerWidth;
            using (Gui.Font(FontStyle.Mono, TimerFontSize))
                timerWidth = MathF.Ceiling(Gui.MeasureText(_capsuleTimer).x);
            float open = CapsulePad + RoundSize + PillGap + StepWidth + PillGap + IconPillWidth + 6.0f + timerWidth + 6.0f + 1.0f + PillGap + StandaloneWidth + CapsulePad;
            float shown = CapsuleShown(session);
            return MathF.Round(CollapsedCapsuleWidth + (open - CollapsedCapsuleWidth) * shown);
        }

        // Fast at the start in both directions.
        private static float CapsuleShown(bool session) =>
            session ? UIAnimation.EaseOut(_capsuleOpen) : 1.0f - UIAnimation.EaseOut(1.0f - _capsuleOpen);

        // The transport capsule. Its edit-mode form is centred on the toolbar (after the scene name when there isn't
        // room), and play mode keeps its left edge, so Play/Pause stays under the cursor and the timer never shifts it.
        // Edit mode: [Play|v] [Standalone|v]. Play mode expands it to the right, without Play's arrow (GameViewMenu):
        // [Pause/Resume] [+1] [Stop] timer | [Standalone|v], tinted green while playing and amber while paused.
        private static void DrawPlayCapsule(float width)
        {
            PlayState state = PlayMode.State;
            bool session = state != PlayState.Edit;
            float shown = CapsuleShown(session);

            using var canvas = Gui.Canvas("##play_capsule", new Vector2(width, CapsuleHeight));
            Painter draw = canvas.Draw;
            Color32 tint = session ? PlayMode.OutlineColor(state) : Style.Color(StyleColor.Border);
            Rect body = Rect.FromXYWH(0.0f, 0.0f, width, CapsuleHeight);
            Capsule(draw, body, CapsulePad + ChevronRounding, (rect, rounding) => draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), rounding));
            Capsule(draw, body, CapsulePad + ChevronRounding, (rect, rounding) => draw.Rect(rect, tint, rounding, 1.0f));

            float top = (CapsuleHeight - RoundSize) * 0.5f;
            float x = CapsulePad;
            Rect round = Rect.FromXYWH(x, top, RoundSize, RoundSize);
            bool canToggle = true;
            Result hit = Gui.HitArea("##play_toggle", round);
            Gui.Tooltip(state switch
            {
                PlayState.Playing => "Pause",
                PlayState.Paused => "Resume",
                _ => "Play in editor",
            } + PlayCommands.ShortcutSuffix(PlayCommands.PlayPauseId) + (session ? string.Empty : $"\nGame view: {GameView.Mode}"));
            bool hovered = canToggle && hit.Hovered();
            Vector2 center = new(round.min.x + RoundSize * 0.5f, round.min.y + RoundSize * 0.5f);
            Color32 fill;
            if (session)
            {
                fill = tint;
                fill.a = (byte)(hovered ? 90 : 60);
            }
            else
            {
                fill = Style.Color(hovered ? StyleColor.ButtonHover : StyleColor.Button);
            }
            if (shown < 1.0f)
                DrawPlayArrow(draw, Rect.FromXYWH(round.max.x + 1.0f, top, PlayArrowWidth, RoundSize), !session, 1.0f - shown);
            if (shown <= 0.0f && !session)
                HalfPill(draw, round, true, fill);
            else
                draw.CircleFilled(center, RoundSize * 0.5f, fill);
            if (session)
                draw.Circle(center, RoundSize * 0.5f - 0.5f, tint, 1.0f);
            Color32 glyph = !canToggle ? Dim() : session ? tint : Style.Color(ImUI.IconTints ? StyleColor.Icon : StyleColor.Text);
            Icon icon = state == PlayState.Playing ? Icon.Pause : Icon.Play;
            draw.Icon(icon, new Vector2(center.x + (icon == Icon.Play ? 1.0f : 0.0f), center.y), 14.0f, glyph);
            if (canToggle && hit.Clicked())
                PlayMode.TogglePlayPause();
            x += RoundSize + PillGap;
            float standaloneLeft = width - CapsulePad - StandaloneWidth;

            float pillTop = (CapsuleHeight - RoundSize) * 0.5f;
            if (shown > 0.0f)
            {
                draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, MathF.Max(standaloneLeft - 2.0f, 0.0f), CapsuleHeight));
                bool paused = state == PlayState.Paused;
                Rect step = Rect.FromXYWH(x, pillTop, StepWidth, RoundSize);
                if (Pill(draw, "##play_step", step, (paused ? "Step one frame" : "Step one frame (pause first)") + PlayCommands.ShortcutSuffix(PlayCommands.StepId), paused, session, shown))
                    PlayMode.Step();
                Vector2 plusSize = Gui.MeasureText("+1");
                draw.Text(new Vector2(MathF.Round(step.min.x + (StepWidth - plusSize.x) * 0.5f), MathF.Round(step.min.y + (RoundSize - plusSize.y) * 0.5f)),
                    Faded(paused ? Style.Color(StyleColor.Text) : Dim(), shown), "+1");
                x += StepWidth + PillGap;

                Rect stop = Rect.FromXYWH(x, pillTop, IconPillWidth, RoundSize);
                if (Pill(draw, "##play_stop", stop, "Stop" + PlayCommands.ShortcutSuffix(PlayCommands.StopId), true, session, shown))
                    PlayMode.Stop();
                Vector2 stopCenter = new(stop.min.x + IconPillWidth * 0.5f, stop.min.y + RoundSize * 0.5f);
                draw.RectFilled(Rect.FromXYWH(stopCenter.x - 5.0f, stopCenter.y - 5.0f, 10.0f, 10.0f), Faded(Style.Color(StyleColor.Text), shown), 1.0f);
                x += IconPillWidth + 6.0f;

                using (Gui.Font(FontStyle.Mono, TimerFontSize))
                {
                    float lineHeight = Gui.MeasureText("0").y;
                    draw.Text(new Vector2(x, MathF.Round((CapsuleHeight - lineHeight) * 0.5f)), Faded(Style.Color(StyleColor.TextDim), shown), _capsuleTimer);
                }
                x = standaloneLeft - PillGap - 1.0f;
                draw.Line(new Vector2(x + 0.5f, 6.0f), new Vector2(x + 0.5f, CapsuleHeight - 6.0f), Faded(Style.Color(StyleColor.Border), shown), 1.0f);
                draw.PopClip();
            }

            Rect standalone = Rect.FromXYWH(standaloneLeft, pillTop, IconPillWidth, RoundSize);
            int running = StandaloneLauncher.RunningCount;
            string? blocked = StandaloneMenu.Blocked;
            bool canLaunch = blocked is null;
            string standaloneTip = $"Play standalone (separate process){PlayCommands.ShortcutSuffix(PlayCommands.StandaloneId)}"
                + (running > 0 ? $"\n{running} running" : string.Empty);
            Result play = Gui.HitArea("##play_standalone", standalone);
            Gui.Tooltip(blocked ?? standaloneTip);
            HalfPill(draw, standalone, true, Style.Color(canLaunch && play.Hovered() ? StyleColor.ButtonHover : StyleColor.Button));
            if (canLaunch && play.Clicked())
                StandaloneLauncher.Launch();
            draw.Icon(Icon.PlayWindow, new Vector2(standalone.min.x + IconPillWidth * 0.5f, standalone.min.y + RoundSize * 0.5f), 16.0f,
                canLaunch ? Style.Color(StyleColor.Icon) : Dim());

            Rect chevron = Rect.FromXYWH(standalone.max.x + 1.0f, pillTop, ChevronWidth, RoundSize);
            Result more = Gui.HitArea("##play_standalone_menu", chevron);
            Gui.Tooltip(blocked ?? "More ways to play standalone");
            if (canLaunch)
                StandaloneMenu.Arrow.Press(more);
            bool open = StandaloneMenu.Arrow.IsOpen;
            HalfPill(draw, chevron, false, Style.Color(open ? StyleColor.Accent : canLaunch && more.Hovered() ? StyleColor.ButtonHover : StyleColor.Button));
            Vector2 tip = new(chevron.min.x + ChevronWidth * 0.5f - 1.0f, chevron.min.y + RoundSize * 0.5f);
            draw.TriangleFilled(new Vector2(tip.x - 4.0f, tip.y - 2.0f), new Vector2(tip.x + 4.0f, tip.y - 2.0f), new Vector2(tip.x, tip.y + 3.0f),
                !canLaunch ? Dim() : Style.Color(open ? StyleColor.Text : StyleColor.TextDim));
        }

        // The arrow beside Play: how the game is shown. Round, and gone while playing.
        private static void DrawPlayArrow(Painter draw, Rect rect, bool enabled, float alpha)
        {
            Result hit = Result.None;
            if (enabled)
            {
                hit = Gui.HitArea("##play_view_menu", rect);
                Gui.Tooltip("How the game is shown");
                GameViewMenu.Arrow.Press(hit);
            }
            bool open = GameViewMenu.Arrow.IsOpen;
            HalfPill(draw, rect, false, Faded(Style.Color(open ? StyleColor.Accent : hit.Hovered() ? StyleColor.ButtonHover : StyleColor.Button), alpha), rect.Height * 0.5f);
            Vector2 tip = new(rect.min.x + rect.Width * 0.5f - 1.5f, rect.min.y + rect.Height * 0.5f);
            draw.TriangleFilled(new Vector2(tip.x - 4.0f, tip.y - 2.0f), new Vector2(tip.x + 4.0f, tip.y - 2.0f), new Vector2(tip.x, tip.y + 3.0f),
                Faded(Style.Color(open ? StyleColor.Text : StyleColor.TextDim), alpha));
        }

        private static Color32 Faded(Color32 color, float alpha)
        {
            color.a = (byte)(color.a * Math.Clamp(alpha, 0.0f, 1.0f));
            return color;
        }

        // One part of a button split in two: round on its outer side, with softer corners on the chevron's.
        private static void HalfPill(Painter draw, Rect rect, bool left, Color32 color, float rightRounding = ChevronRounding)
        {
            float rounding = left ? rect.Height * 0.5f : rightRounding;
            draw.PushClip(rect);
            draw.RectFilled(Rect.FromXYWH(left ? rect.min.x : rect.min.x - rounding, rect.min.y, rect.Width + rounding, rect.Height), color, rounding);
            draw.PopClip();
        }

        // Draws a shape that is round on the left and has corners of the given rounding on the right.
        private static void Capsule(Painter draw, Rect rect, float rightRounding, Action<Rect, float> shape)
        {
            float middle = MathF.Floor(rect.Width * 0.5f);
            draw.PushClip(Rect.FromXYWH(rect.min.x, rect.min.y, middle, rect.Height));
            shape(rect, rect.Height * 0.5f);
            draw.PopClip();
            draw.PushClip(Rect.FromXYWH(rect.min.x + middle, rect.min.y, rect.Width - middle, rect.Height));
            shape(rect, rightRounding);
            draw.PopClip();
        }

        // A round-ended button inside the capsule; returns whether it was clicked.
        private static bool Pill(Painter draw, string id, Rect rect, string tooltip, bool enabled, bool live, float alpha)
        {
            Result hit = Result.None;
            if (live)
            {
                hit = Gui.HitArea(id, rect);
                Gui.Tooltip(tooltip);
            }
            bool hovered = enabled && hit.Hovered();
            draw.RectFilled(rect, Faded(Style.Color(hovered ? StyleColor.ButtonHover : StyleColor.Button), alpha), rect.Height * 0.5f);
            return enabled && hit.Clicked();
        }

        private static Color32 Dim()
        {
            Color32 dim = Style.Color(StyleColor.TextDim);
            dim.a = 120;
            return dim;
        }

        private static void DrawStatusBar()
        {
            EditorLog.Drain();
            float height = Gui.MeasureText("A").y;
            using var canvas = Gui.Canvas("##shell_status", new Vector2(0.0f, height));
            Painter draw = canvas.Draw;

            _versionText ??= $"{ScriptRuntime.RendererLabel}  |  XGE {ScriptRuntime.EngineVersion}";
            Color32 dim = Style.Color(StyleColor.TextDim);
            float versionWidth = Gui.MeasureText(_versionText).x + StatusGap;
            float room = canvas.Size.x - MessageMinWidth - LevelMeter.BarWidth - (BackgroundTasks.Tasks.Count > 0 ? TaskChipRoom : 0.0f);
            bool showVersion = room >= versionWidth;
            float right = canvas.Size.x;
            if (showVersion)
            {
                draw.Text(new Vector2(right - versionWidth + StatusGap, 0.0f), dim, _versionText);
                right -= versionWidth;
            }
            right = LevelMeter.Draw(draw, right, height, room >= versionWidth + LevelMeter.NumberWidth) - StatusGap;

            IReadOnlyList<LogEntry> entries = EditorLog.Entries;
            if (entries.Count == 0)
            {
                DrawTaskChip(draw, right, height);
                draw.Text(new Vector2(0.0f, 0.0f), dim, "Ready");
                return;
            }

            float chipLeft = DrawTaskChip(draw, right, height);
            string shortcutStatus = Subsystem.Get<xg.editor.Tools>()?.Shortcuts.Status ?? string.Empty;
            if (shortcutStatus.Length > 0)
            {
                draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, Math.Max(chipLeft - 16.0f, 0.0f), height));
                draw.Text(new Vector2(0.0f, 0.0f), Style.Color(StyleColor.Accent), shortcutStatus);
                draw.PopClip();
                return;
            }
            LogEntry latest = entries[^1];
            float messageWidth = Math.Max(chipLeft - 16.0f, 0.0f);
            Rect message = Rect.FromXYWH(0.0f, 0.0f, messageWidth, height);
            ConsolePanel.LevelVisual(latest.Type, out Icon icon, out StyleColor color);
            draw.Icon(icon, new Vector2(7.0f, height * 0.5f), 12.0f, Style.Color(color));
            draw.PushClip(message);
            draw.Text(new Vector2(18.0f, 0.0f), dim, latest.FirstLine);
            draw.PopClip();
            if (Gui.HitArea("##shell_status_log", message).Clicked())
                Panel.Open<ConsolePanel>().Focus();
            Gui.Tooltip("Open the Console");
        }

        // ------------------------------------------------------------
        // Background tasks
        // ------------------------------------------------------------
        // Draws the chip ending at right (when there are tasks) and the hover panel; returns the chip's left edge.
        private static float DrawTaskChip(Painter draw, float right, float height)
        {
            IReadOnlyList<BackgroundTask> tasks = BackgroundTasks.Tasks;
            if (tasks.Count == 0)
            {
                _taskPanelUntil = 0;
                return right;
            }
            int running = tasks.Count(t => t.State != BackgroundTaskState.Queued);
            string text = BackgroundTasks.BatchTotal == 1
                ? BackgroundTasks.Verb()
                : $"{BackgroundTasks.Verb()} {Math.Min(BackgroundTasks.BatchDone + running, BackgroundTasks.BatchTotal)} of {BackgroundTasks.BatchTotal}";
            float textWidth = Gui.MeasureText(text).x;
            float width = 8.0f + 12.0f + 6.0f + textWidth + 8.0f + TaskBarWidth + 8.0f;
            Rect chip = Rect.FromXYWH(right - width, -1.0f, width, height + 2.0f);
            Result hit = Gui.HitArea("##shell_tasks", chip);
            draw.RectFilled(chip, Style.Color(hit.Hovered() ? StyleColor.ButtonHover : StyleColor.HeaderBg), 4.0f);
            draw.Rect(chip, Style.Color(StyleColor.Border), 4.0f);
            float cy = chip.min.y + chip.Height * 0.5f;
            DrawSpinner(draw, new Vector2(chip.min.x + 14.0f, cy), 5.0f);
            draw.Text(new Vector2(chip.min.x + 26.0f, 0.0f), Style.Color(StyleColor.Text), text);
            Rect bar = Rect.FromXYWH(chip.max.x - 8.0f - TaskBarWidth, cy - 2.0f, TaskBarWidth, 4.0f);
            bool unknown = tasks.All(t => t.State != BackgroundTaskState.Queued && t.Progress < 0.0f);
            DrawBar(draw, bar, unknown ? -1.0f : BackgroundTasks.OverallProgress());

            long now = Environment.TickCount64;
            if (hit.Hovered())
                _taskPanelUntil = now + TaskPanelGraceMilliseconds;
            if (_taskPanelPinned || now < _taskPanelUntil)
                DrawTaskPanel(chip, tasks, running);
            return chip.min.x;
        }

        private static void DrawTaskPanel(Rect chip, IReadOnlyList<BackgroundTask> tasks, int running)
        {
            float bodyHeight = Math.Min(tasks.Count * TaskCardHeight, TaskBodyMaxHeight);
            float panelHeight = TaskHeaderHeight + bodyHeight + 2.0f;
            Vector2 position = new(chip.max.x - TaskPanelWidth, chip.min.y - panelHeight - 6.0f);
            using var overlay = Gui.Overlay("shell_tasks_panel", position, new Vector2(TaskPanelWidth, panelHeight));
            if (!overlay.IsOpen)
                return;
            bool hovered = false;
            using (var header = Gui.Canvas("##tasks_header", new Vector2(TaskPanelWidth, TaskHeaderHeight)))
            {
                Painter draw = header.Draw;
                Rect area = Rect.FromXYWH(0.0f, 0.0f, TaskPanelWidth, TaskHeaderHeight);
                hovered |= Gui.HitArea("##tasks_header_hit", area).Hovered();
                draw.RectFilled(area, Style.Color(StyleColor.PanelHeaderBg));
                DrawSpinner(draw, new Vector2(16.0f, TaskHeaderHeight * 0.5f), 5.0f);
                float textY = (TaskHeaderHeight - Gui.MeasureText("A").y) * 0.5f;
                const string title = "Background tasks";
                float x = 30.0f;
                using (Gui.Font(FontStyle.Bold))
                {
                    draw.Text(new Vector2(x, textY), Style.Color(StyleColor.Text), title);
                    x += Gui.MeasureText(title).x + 6.0f;
                }
                draw.Text(new Vector2(x, textY), Style.Color(StyleColor.TextDim), $"· {running} running, {tasks.Count - running} queued");
            }

            using (var body = Gui.ScrollArea("##tasks_body", new Vector2(TaskPanelWidth, bodyHeight)))
            {
                if (body.IsOpen)
                {
                    float width = Math.Max(Gui.AvailableSize.x, 1.0f);
                    using var canvas = Gui.Canvas("##tasks_cards", new Vector2(width, tasks.Count * TaskCardHeight));
                    Painter draw = canvas.Draw;
                    float y = 0.0f;
                    foreach (BackgroundTask task in tasks.OrderBy(t => t.State == BackgroundTaskState.Queued).ThenBy(t => t.Id))
                    {
                        hovered |= DrawTaskCard(draw, task, Rect.FromXYWH(0.0f, y, width, TaskCardHeight));
                        y += TaskCardHeight;
                    }
                }
            }
            if (hovered)
                _taskPanelUntil = Environment.TickCount64 + TaskPanelGraceMilliseconds;
        }

        private static bool DrawTaskCard(Painter draw, BackgroundTask task, Rect card)
        {
            bool hovered = Gui.HitArea($"##task{task.Id}", card).Hovered();
            draw.Line(new Vector2(card.min.x, card.max.y - 0.5f), new Vector2(card.max.x, card.max.y - 0.5f), Style.Color(StyleColor.Border));
            BackgroundTaskState state = task.State;
            float progress = task.Progress;
            Color32 text = Style.Color(state == BackgroundTaskState.Queued ? StyleColor.TextDim : StyleColor.Text);
            Color32 dim = Style.Color(StyleColor.TextDim);
            float lineHeight = Gui.MeasureText("A").y;
            draw.Icon(task.Icon, new Vector2(card.min.x + 16.0f, card.min.y + 6.0f + lineHeight * 0.5f), 13.0f, Style.Color(StyleColor.Icon));

            float right = card.max.x - 8.0f;
            if (task.CanCancel && state != BackgroundTaskState.Canceling)
            {
                Rect cancel = Rect.FromXYWH(right - 16.0f, card.min.y + 5.0f, 16.0f, 16.0f);
                Result hit = Gui.HitArea($"##task_cancel{task.Id}", cancel);
                hovered |= hit.Hovered();
                Gui.Tooltip("Cancel");
                if (hit.Hovered())
                    draw.RectFilled(cancel, Style.Color(StyleColor.ButtonHover), 3.0f);
                draw.Icon(Icon.WinClose, new Vector2(cancel.min.x + 8.0f, cancel.min.y + 8.0f), 10.0f, dim);
                if (hit.Clicked())
                    task.Cancel();
                right = cancel.min.x - 6.0f;
            }
            TimeSpan elapsed = task.Elapsed;
            string amount = state == BackgroundTaskState.Queued ? "Queued"
                : progress < 0.0f ? $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}"
                : $"{Math.Clamp(progress, 0.0f, 1.0f) * 100.0f:0}%";
            float amountWidth = Gui.MeasureText(amount).x;
            draw.Text(new Vector2(right - amountWidth, card.min.y + 6.0f), dim, amount);
            draw.PushClip(Rect.FromXYWH(card.min.x + 30.0f, card.min.y, Math.Max(right - amountWidth - 36.0f - card.min.x, 1.0f), card.Height));
            draw.Text(new Vector2(card.min.x + 30.0f, card.min.y + 6.0f), text, task.Title);
            draw.Text(new Vector2(card.min.x + 30.0f, card.min.y + 8.0f + lineHeight), dim, task.Stage);
            draw.PopClip();
            Rect bar = Rect.FromXYWH(card.min.x + 30.0f, card.max.y - 9.0f, card.Width - 38.0f, 4.0f);
            DrawBar(draw, bar, state == BackgroundTaskState.Queued ? 0.0f : progress);
            return hovered;
        }

        // A 4 px bar: filled to progress (0..1), or a moving segment when progress is below 0.
        private static void DrawBar(Painter draw, Rect bar, float progress)
        {
            draw.RectFilled(bar, Style.Color(StyleColor.SegmentBg), 2.0f);
            Color32 accent = Style.Color(StyleColor.Accent);
            if (progress < 0.0f)
            {
                float t = Environment.TickCount64 % 1200 / 1200.0f;
                float segment = bar.Width * 0.3f;
                float x = bar.min.x - segment + (bar.Width + segment) * t;
                float left = Math.Max(x, bar.min.x);
                float rightEdge = Math.Min(x + segment, bar.max.x);
                if (rightEdge > left)
                    draw.RectFilled(new Rect(new Vector2(left, bar.min.y), new Vector2(rightEdge, bar.max.y)), accent, 2.0f);
                return;
            }
            float fill = bar.Width * Math.Clamp(progress, 0.0f, 1.0f);
            if (fill >= 1.0f)
                draw.RectFilled(Rect.FromXYWH(bar.min.x, bar.min.y, fill, bar.Height), accent, 2.0f);
        }

        // A rotating three-quarter arc.
        private static void DrawSpinner(Painter draw, Vector2 center, float radius)
        {
            const int Segments = 12;
            float start = UIAnimation.Enabled ? Environment.TickCount64 % 1000 / 1000.0f * MathF.Tau : 0.0f;
            Span<Vector2> points = stackalloc Vector2[Segments + 1];
            for (int i = 0; i <= Segments; i++)
            {
                float angle = start + i * (MathF.Tau * 0.75f / Segments);
                points[i] = new Vector2(center.x + MathF.Cos(angle) * radius, center.y + MathF.Sin(angle) * radius);
            }
            draw.Polyline(points, Style.Color(StyleColor.Accent), false, 1.6f);
        }
    }
}
