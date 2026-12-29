// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The selected mood's shared draft as a tool driver, so the Inspector asks before it leaves unapplied changes.
    public sealed class MoodDriver : IToolDriver
    {
        public MoodDriver(string path) => Mood = MoodDraft.OfPath(path);

        public MoodDraft? Mood { get; }
        public bool HasPendingChanges => Mood?.HasPendingChanges == true;

        public void Apply() => Mood?.Apply();

        public void Revert() => Mood?.Revert();
    }

    // Per-Inspector UI state of the Mood tool. The tab stays when another mood is selected.
    internal sealed class MoodViewState
    {
        private MoodDraft? _shown;

        public MoodPart Part { get; set; }
        public MoodCardsState Cards { get; } = new();
        public TagField Tags { get; } = new("##mood_tags", TagFieldMode.Asset);

        public void Show(MoodDraft? mood)
        {
            if (ReferenceEquals(mood, _shown))
                return;
            _shown = mood;
            Tags.Reset(false);
        }
    }

    // A mood asset (.xpp): vertical tabs All and Visuals, then the cards every Inspector of a mood shares (MoodCards).
    [InspectorTool("Mood", Icon = "Lighting", Priority = 0, Tooltip = "The settings the selected mood overrides")]
    public sealed class MoodInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && MoodAsset.IsMood(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new MoodDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            MoodViewState view = context.View.State<MoodViewState>();
            MoodDraft? mood = MoodDraft.Of((context.Driver as MoodDriver)?.Mood?.Guid);
            view.Show(mood);
            bool stripRight = TabStrip.Detect(Gui.PanelPlacement) == PanelSide.Left;
            using (Gui.Horizontal(0.0f))
            {
                if (!stripRight)
                    DrawTabs(view, mood, TabEdge.Left);
                DrawContent(context, view, mood);
                if (stripRight)
                    DrawTabs(view, mood, TabEdge.Right);
            }
        }

        private static void DrawTabs(MoodViewState view, MoodDraft? mood, TabEdge edge)
        {
            SideTab visuals = MoodCards.VisualsTab(mood);
            visuals.DividerBefore = true;
            int selected = (int)view.Part;
            SideTabs.Draw("##mood_tabs", 0.0f, edge, new[] { SideTab.All("All"), visuals }, ref selected);
            view.Part = (MoodPart)selected;
        }

        private static void DrawContent(InspectorToolContext context, MoodViewState view, MoodDraft? mood)
        {
            using var area = Gui.ScrollArea("##mood", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));
            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(mood is not null ? AssetNames.DisplayName(mood.Path) : "Mood");
                Gui.FlexibleSpace();
                context.DrawLock();
            }
            Gui.Space(2.0f);
            if (mood is null)
            {
                Gui.Label("This mood can't be read.");
                return;
            }
            MoodCards.Header(mood, string.Empty, null);
            MoodCards.Draw(mood, view.Cards);
            if (view.Part != MoodPart.All || mood.Error is not null || ProjectService.Assets is not { } assets)
                return;
            Gui.Space(2.0f);
            using (Gui.Card("##tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                view.Tags.OnDraftGUI(assets.Tags, assets.Index, mood.Tags);
        }
    }
}
