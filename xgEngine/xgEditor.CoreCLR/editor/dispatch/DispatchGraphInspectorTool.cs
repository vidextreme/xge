// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // What the selected Dispatch Graph asset holds, and the way into its panel.
    [InspectorTool("Dispatch Graph", Icon = nameof(Icon.Graph), Priority = 0, Tooltip = "What the selected Dispatch Graph holds")]
    public sealed class DispatchGraphInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && DispatchGraphAsset.IsDispatchGraph(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) => null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            using ScrollAreaScope area = Gui.ScrollArea("##dispatchgraph", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen || context.Selection.ActiveObject is not AssetRef asset)
                return;
            ChoreoInspectorUI.Header(context, AssetNames.DisplayName(asset.Path));
            if (DispatchGraphDriver.OfPath(asset.Path) is not { } graph)
            {
                Gui.Label("This Dispatch Graph can't be read.");
                return;
            }
            using var card = Gui.Card("##graph", "Dispatch Graph", Icon.Graph, null, AssetIndex.DispatchGraphColor);
            if (graph.Error is { } error)
                KitGui.WrappedLabel(error);
            foreach (DispatchFlow flow in Enum.GetValues<DispatchFlow>())
            {
                string[] names = graph.Draft.InOrder().Where(g => g.Flow == flow).Select(g => g.Name + (!g.Enabled ? " (off)" : g.Parallel ? " (parallel)" : string.Empty)).ToArray();
                Gui.PropertyLabel(DispatchProjectSettings.Label(flow), names.Length == 0 ? "No groups" : names.Length == 1 ? "1 group" : $"{names.Length} groups");
                if (names.Length > 0)
                    KitGui.WrappedLabel(string.Join(", ", names));
            }
            Gui.PropertyLabel("Used by", string.Join(", ", DispatchGraphPanel.UsersOf(graph.Guid)) is { Length: > 0 } users ? users : "Nothing yet");
            if (graph.HasPendingChanges)
                Gui.Label("Unsaved changes");
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using var row = Gui.Canvas("##graph_open", new Vector2(width, 24.0f));
            if (ToggleButton.Draw(row.Draw, "##open", Rect.FromXYWH(1.0f, 0.0f, width - 2.0f, 22.0f), Icon.Graph, null, "Open in Dispatch Graph", null, "Edit its groups and their order", false, true, ToggleDot.None).Clicked())
                DispatchGraphPanel.OpenGraph(asset.Path);
        }
    }
}
