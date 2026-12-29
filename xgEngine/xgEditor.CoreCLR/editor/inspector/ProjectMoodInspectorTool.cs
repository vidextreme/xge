// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Selects the project's part of the mood stack.
    public readonly record struct ProjectMoodRef;

    // The project's part of the mood stack, selected on the Mood Map: its pipeline and the default mood, in the same
    // vertical tabs as a mood asset. Which ones it uses is set in Project Settings.
    [InspectorTool("Project Mood", Icon = "Lighting", Priority = 985, Tooltip = "The project's pipeline and default mood")]
    public sealed class ProjectMoodInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.Length == 1 && selection[0] is ProjectMoodRef ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            MoodViewState view = context.View.State<MoodViewState>();
            MoodDraft? mood = MoodDraft.Of(PipelineRuntime.ProjectMood);
            bool stripRight = TabStrip.Detect(Gui.PanelPlacement) == PanelSide.Left;
            using (Gui.Horizontal(0.0f))
            {
                if (!stripRight)
                    view.Part = MoodCards.Tabs("##project_mood_tabs", mood, view.Part, TabEdge.Left);
                DrawContent(context, view, mood);
                if (stripRight)
                    view.Part = MoodCards.Tabs("##project_mood_tabs", mood, view.Part, TabEdge.Right);
            }
        }

        private static void DrawContent(InspectorToolContext context, MoodViewState view, MoodDraft? mood)
        {
            using var area = Gui.ScrollArea("##project_mood", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));
            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label("Project");
                Gui.FlexibleSpace();
                context.DrawLock();
            }
            Gui.Space(2.0f);
            if (view.Part == MoodPart.All)
            {
                using (Gui.Card("##project_rendering", "Rendering", Icon.Effects, null, AssetIndex.PipelineColor))
                {
                    Gui.PropertyLabel("Default Pipeline", NameOf(PipelineRuntime.DefaultPipeline, "Engine Pipeline"));
                    Gui.PropertyLabel("Default Mood", NameOf(PipelineRuntime.ProjectMood, "None"));
                    if (Gui.Button("Project Settings..."))
                        ProjectSettingsDialog.Open(PipelineRuntime.SettingsId);
                    Gui.Tooltip("Change the project's pipeline and default mood");
                }
                Gui.Space(2.0f);
            }
            MoodCards.Header(mood, "Project Settings", null);
            if (mood is not null)
                MoodCards.Draw(mood, view.Cards, view.Part);
        }

        private static string NameOf(string guid, string none) => guid.Length == 0 ? none : ProjectService.Assets?.PathOf(guid) is string path ? AssetNames.DisplayName(path) : "Missing";
    }
}
