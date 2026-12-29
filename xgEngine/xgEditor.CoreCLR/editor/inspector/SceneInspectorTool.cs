// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Per-Inspector UI state of the Scene tool.
    internal sealed class SceneSettingsViewState
    {
        public MoodPart Part { get; set; }
        public MoodCardsState Cards { get; } = new();
        public AssetPicker Pipeline { get; } = new();
        public AssetPicker Mood { get; } = new();
    }

    // The scene selected in the Hierarchy: its Scene Settings (pipeline and mood) and the mood itself, in the same vertical
    // tabs as a mood asset. A locked scene's settings are read-only; the mood is a file of its own and stays editable.
    [InspectorTool("Scene", Icon = "Scene", Priority = 985, Tooltip = "The pipeline and mood of the selected scene")]
    public sealed class SceneInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.Length == 1 && selection[0] is SceneRef ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            if (!context.Selection.Items<SceneRef>().Any() || SceneManager.Resolve(context.Selection.Items<SceneRef>().First()) is not { } scene)
                return;
            SceneSettingsViewState view = context.View.State<SceneSettingsViewState>();
            MoodDraft? mood = MoodDraft.Of(scene.Settings.Mood);
            bool stripRight = TabStrip.Detect(Gui.PanelPlacement) == PanelSide.Left;
            using (Gui.Horizontal(0.0f))
            {
                if (!stripRight)
                    DrawTabs(view, mood, TabEdge.Left);
                DrawContent(context, view, scene, mood);
                if (stripRight)
                    DrawTabs(view, mood, TabEdge.Right);
            }
        }

        private static void DrawTabs(SceneSettingsViewState view, MoodDraft? mood, TabEdge edge)
        {
            SideTab visuals = MoodCards.VisualsTab(mood);
            visuals.DividerBefore = true;
            int selected = (int)view.Part;
            SideTabs.Draw("##scene_tabs", 0.0f, edge, new[] { SideTab.All("All"), visuals }, ref selected);
            view.Part = (MoodPart)selected;
        }

        private static void DrawContent(InspectorToolContext context, SceneSettingsViewState view, EditorScene scene, MoodDraft? mood)
        {
            using var area = Gui.ScrollArea("##scene_settings", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));
            bool readOnly = scene.Locked || PlayMode.IsActive;
            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(scene.Name);
                Gui.FlexibleSpace();
                if (scene.Locked)
                    Gui.Label("locked");
                context.DrawLock();
            }
            Gui.Space(2.0f);
            if (view.Part == MoodPart.All)
            {
                DrawRendering(view, scene, readOnly);
                Gui.Space(2.0f);
            }
            MoodCards.Header(mood, scene.Name, readOnly ? null : guid => SceneManager.EditSettings(scene, s => s.Mood = guid));
            if (mood is not null)
                MoodCards.Draw(mood, view.Cards);
        }

        private static void DrawRendering(SceneSettingsViewState view, EditorScene scene, bool readOnly)
        {
            using var card = Gui.Card("##scene_rendering", "Rendering", Icon.Effects, null, AssetIndex.PipelineColor);
            using (Gui.Disabled(readOnly))
            {
                string pipeline = scene.Settings.Pipeline;
                if (view.Pipeline.Field("scene_pipeline", "Pipeline", "pipeline", ref pipeline))
                    SceneManager.EditSettings(scene, s => s.Pipeline = pipeline);
                Gui.Tooltip("The pipeline the Scene and Game views run while this scene is in use (none = the project's)");
                string mood = scene.Settings.Mood;
                if (view.Mood.Field("scene_mood", "Mood", "mood", ref mood))
                    SceneManager.EditSettings(scene, s => s.Mood = mood);
                Gui.Tooltip("The mood over the project's default mood while this scene is in use (none = only the project's)");
            }
            if (PlayMode.IsActive)
                Gui.Label("Stop play mode to change these.");
            else if (scene.Settings.IsUsed && SceneManager.SettingsInUse is { } used && used != scene)
                Gui.Label($"Waiting: {used.Name} was loaded first and its settings are in use.");
        }
    }
}
