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
        public AssetPicker Graph { get; } = new();
    }

    // The scene selected in the Hierarchy: its Scene Settings (pipeline, mood and Dispatch Graph) and the mood itself, in the same vertical
    // tabs as a mood asset. A locked scene's settings are read-only; the mood is a file of its own and stays editable.
    [InspectorTool("Scene", Icon = "Scene", Priority = 985, Tooltip = "The pipeline, mood and Dispatch Graph of the selected scene")]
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
                    view.Part = MoodCards.Tabs("##scene_tabs", mood, view.Part, TabEdge.Left);
                DrawContent(context, view, scene, mood);
                if (stripRight)
                    view.Part = MoodCards.Tabs("##scene_tabs", mood, view.Part, TabEdge.Right);
            }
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
                DrawDispatch(view, scene, readOnly);
                Gui.Space(2.0f);
                DrawWhenAdded(scene, readOnly);
                Gui.Space(2.0f);
            }
            MoodCards.Header(mood, scene.Name, readOnly ? null : guid => SceneManager.EditSettings(scene, s => s.Mood = guid));
            if (mood is not null)
                MoodCards.Draw(mood, view.Cards, view.Part);
        }

        private static void DrawRendering(SceneSettingsViewState view, EditorScene scene, bool readOnly)
        {
            using var card = Gui.Card("##scene_rendering", "Rendering", Icon.Effects, null, AssetIndex.PipelineColor);
            using (Gui.Disabled(readOnly))
            {
                view.Pipeline.NoneLabel = PipelineRuntime.ProjectGamePipeline is { Length: > 0 } projectPipeline ? $"None ({AssetBrowser.NameOf(projectPipeline)})" : "None";
                view.Mood.NoneLabel = PipelineRuntime.ProjectMood is { Length: > 0 } projectMood ? $"None ({AssetBrowser.NameOf(projectMood)})" : "None";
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
        }

        private static void DrawDispatch(SceneSettingsViewState view, EditorScene scene, bool readOnly)
        {
            using var card = Gui.Card("##scene_dispatch", "Dispatch Graph", Icon.Graph, null, AssetIndex.DispatchGraphColor);
            string graph = scene.Settings.DispatchGraph;
            using (Gui.Disabled(readOnly))
            {
                view.Graph.NoneLabel = DispatchGraphs.NoneLabel;
                if (view.Graph.Field("scene_graph", "Dispatch Graph", "dispatchgraph", ref graph))
                    SceneManager.EditSettings(scene, s => s.DispatchGraph = graph);
                Gui.Tooltip("The order functions run in while this scene is in use. It replaces the project's graph (none = the project's)");
            }
            string shown = graph.Length > 0 ? graph : DispatchGraphs.Default;
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f), half = width * 0.5f;
            using (var row = Gui.Canvas("##scene_graph_buttons", new Vector2(width, 24.0f)))
            {
                if (ToggleButton.Draw(row.Draw, "##open", Rect.FromXYWH(1.0f, 0.0f, half - 2.0f, 22.0f), Icon.Graph, null, "Open", null, "Show it in the Dispatch Graph panel", false, shown.Length > 0, ToggleDot.None).Clicked())
                    DispatchGraphPanel.OpenGuid(shown, scene == SceneManager.Active && graph.Length > 0);
                if (ToggleButton.Draw(row.Draw, "##new", Rect.FromXYWH(half + 1.0f, 0.0f, half - 2.0f, 22.0f), Icon.Plus, null, "New...", null, "Make a graph and use it in this scene", false, !readOnly, ToggleDot.None).Clicked())
                    AssetCreate.DispatchGraphFor(DispatchGraphPanel.FolderFor(scene), scene.Name, path => DispatchGraphPanel.UseNew(scene, path));
            }
            string used = DispatchGraphs.InUse is { Length: > 0 } inUse ? AssetBrowser.NameOf(inUse) : "none, everything runs in Default";
            string? waiting = DispatchGraphs.WaitingReason(scene);
            KitGui.WrappedLabel($"Dispatch Graph in use: {used}{(waiting is null ? string.Empty : $" ({waiting})")}");
        }

        // How the scene competes with others that are loaded with it.
        private static void DrawWhenAdded(EditorScene scene, bool readOnly)
        {
            using var card = Gui.Card("##scene_added", "When Added", Icon.Scene, null, Style.Color(StyleColor.IconWarning));
            using (Gui.Disabled(readOnly))
            {
                bool retain = scene.Settings.Behavior == SceneBehavior.RetainCurrent;
                if (KitGui.ChoiceRow("scene_behavior", "Behavior", KitGui.LabelWidth(Gui.AvailableSize.x), ref retain,
                        ("Override", "Its pipeline, mood and Dispatch Graph take over when it loads next to other scenes", true),
                        ("Retain Current", "What is in use stays; this scene counts only while no Override scene is loaded", true)))
                    SceneManager.EditSettings(scene, s => s.Behavior = retain ? SceneBehavior.RetainCurrent : SceneBehavior.Override);
                int priority = scene.Settings.Priority;
                if (Gui.Field("Priority", ref priority))
                    SceneManager.EditSettings(scene, s => s.Priority = priority);
                Gui.Tooltip("Of scenes with the same Behavior the higher Priority is used; between equal ones the scene loaded last (Retain Current: first)");
                Span<float> duration = stackalloc float[1] { scene.Settings.BlendDuration };
                if (Gui.Field("Blend Duration", duration, NumberFieldStyle.Tagged("s"), 0.05f))
                {
                    float seconds = Math.Clamp(duration[0], 0.0f, 600.0f);
                    SceneManager.EditSettings(scene, s => s.BlendDuration = seconds);
                }
                Gui.Tooltip("Seconds the look fades when this scene takes over, or when it is in use and unloads (0 = at once). The first scene always shows at once");
            }
            KitGui.WrappedLabel(SceneManager.WaitingReason(scene) ?? "This scene is in use.");
        }
    }
}
