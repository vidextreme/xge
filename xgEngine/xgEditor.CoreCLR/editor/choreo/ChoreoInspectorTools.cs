// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    internal static class ChoreoInspectorUI
    {
        // The name in bold, the lock at the right.
        public static void Header(InspectorToolContext context, string name)
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));
            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(name);
                Gui.FlexibleSpace();
                context.DrawLock();
            }
            Gui.Space(2.0f);
        }
    }

    public sealed class ChoreoStepViewState
    {
        public TagField Tags { get; } = new("##choreostep_tags", TagFieldMode.Asset);
    }

    // The selected Step asset: the Step it is and the values every graph starts from.
    [InspectorTool("Step Asset", Icon = nameof(Icon.StepAsset), Priority = 0, Tooltip = "The Step and the values of the selected Step asset")]
    public sealed class ChoreoStepInspectorTool : IInspectorTool
    {
        private readonly ChoreoRowMarks _marks = new();

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ChoreoStepAsset.IsStep(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) => selection.ActiveObject is AssetRef asset ? new ChoreoStepDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            ChoreoStepDriver? driver = context.Driver as ChoreoStepDriver;
            using ScrollAreaScope area = Gui.ScrollArea("##choreostep", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            ChoreoInspectorUI.Header(context, driver?.Name ?? "Step Asset");
            if (driver is null || driver.Error is not null)
            {
                Gui.Label(driver?.Error ?? "This Step asset can't be read.");
                return;
            }
            ChoreoStepData data = driver.Asset.Data;
            ChoreoStepDesc? desc = ChoreoScripts.Catalog.Step(data.Step);
            using (Gui.Card("##step", desc?.Title ?? "Step", Icon.StepAsset, null, Style.Color(StyleColor.Icon)))
            {
                List<ChoreoStepDesc> all = ChoreoScripts.Catalog.Steps.OrderBy(s => s.Category, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase).ToList();
                if (ChoreoFields.Combo("Step", desc is null ? -1 : all.IndexOf(desc), all.Select(s => s.Category.Length > 0 ? $"{s.Category} > {s.Title}" : s.Title).ToList(), out int picked))
                {
                    data.Step = all[picked].Key;
                    foreach (string gone in data.Values.Select(v => v.Key).Where(name => all[picked].Param(name) is null).ToArray())
                        data.Values.Remove(gone);
                    desc = all[picked];
                }
                if (desc is null)
                    ChoreoFields.Wrapped("##step_missing", data.Step.Length == 0 ? "Pick the Step this asset holds values for." : $"{data.Step.Split(',')[0]} no longer exists.", ChoreoGraphEditorPanel.IssueColor);
                else
                {
                    if (desc.Tooltip.Length > 0)
                        ChoreoFields.Wrapped("##step_tip", desc.Tooltip, Style.Color(StyleColor.TextDim));
                    foreach (ChoreoParamDesc param in desc.Params)
                        if (!param.IsSlot)
                            DrawParam(driver, desc, param);
                }
            }
            Gui.Space(2.0f);
            using (Gui.Card("##tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                if (ProjectService.Assets is { } assets)
                    context.View.State<ChoreoStepViewState>().Tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
            if (!driver.HasPendingChanges)
                return;
            Gui.Space(2.0f);
            using (Gui.Card("##pending", "Unapplied changes", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
                switch (ChoreoFields.Buttons("##pending_actions", (Icon.None, "Revert", "Back to the saved values", true), (Icon.None, "Apply", "Save it for every graph that uses it", true)))
                {
                    case 0:
                        driver.Revert();
                        break;
                    case 1:
                        driver.Apply();
                        break;
                }
        }

        private void DrawParam(ChoreoStepDriver driver, ChoreoStepDesc desc, ChoreoParamDesc param)
        {
            ChoreoStepData data = driver.Asset.Data;
            JsonNode? own = ChoreoScope.Field(data.Values, param);
            void Clear()
            {
                foreach (string name in param.Former.Append(param.Name))
                    data.Values.Remove(name);
            }
            _marks.Own = own is not null && !JsonNode.DeepEquals((own as JsonObject)?["value"], (param.Default as JsonObject)?["value"]);
            _marks.Tooltip = "Differs from the default in code";
            _marks.Revert = Clear;
            IPropertyRowDecorator? before = EditorGUI.RowDecorator;
            EditorGUI.RowDecorator = _marks;
            try
            {
                if (ChoreoFields.Param($"step_{driver.Guid}_{param.Name}", desc.Key, param, false, own ?? param.Default, out JsonNode? edited))
                {
                    Clear();
                    data.Values[param.Name] = edited;
                }
            }
            finally
            {
                EditorGUI.RowDecorator = before;
            }
        }
    }

    // What the selected Choreo Graph holds, and the way into its editor.
    [InspectorTool("Choreo Graph", Icon = nameof(Icon.Graph), Priority = 0, Tooltip = "What the selected Choreo Graph holds")]
    public sealed class ChoreoGraphInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ChoreoGraphAsset.IsChoreoGraph(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) => null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            using ScrollAreaScope area = Gui.ScrollArea("##choreograph", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen || context.Selection.ActiveObject is not AssetRef asset)
                return;
            ChoreoInspectorUI.Header(context, Path.GetFileNameWithoutExtension(asset.Path));
            if (ProjectService.Assets?.GuidOf(asset.Path) is not { } guid || ChoreoGraphFiles.Get(guid) is not { } graph)
            {
                Gui.Label("This Choreo Graph can't be read.");
                return;
            }
            using (Gui.Card("##graph", "Choreo Graph", Icon.Graph, null, AssetIndex.ChoreoGraphColor))
            {
                Gui.PropertyLabel("Pages", $"{graph.Pages.Count(p => !p.IsSubpage)} (subpages: {graph.Pages.Count(p => p.IsSubpage)})");
                Gui.PropertyLabel("Steps", graph.Nodes.Count(n => n.Kind == ChoreoNodeKind.Step).ToString());
                Gui.PropertyLabel("Slots", string.Join(", ", graph.Slots.Select(s => s.Name)));
                Gui.PropertyLabel("Blackboard", graph.Blackboard.Count == 0 ? "Empty" : string.Join(", ", graph.Blackboard.Select(e => e.Name)));
                Gui.PropertyLabel("Signals", graph.Signals.Length == 0 ? "None" : ChoreoCatalog.ShortName(graph.Signals));
                if (ChoreoFields.Buttons("##open", (Icon.Graph, "Open in Choreo Graph Editor", "Same as a double-click in the Navigator", true)) == 0)
                    ChoreoGraphEditorPanel.Open(asset.Path);
            }
        }
    }

    // Create Choreo Graph: the Scene > Assets button and the Navigator's background entry.
    public static class ChoreoCommands
    {
        public static string Folder => ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.Folder ?? AssetIndex.RootFolder;

        [ToolButton("Create Choreo Graph", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Graph), Priority = 42,
            Validate = nameof(HasProject), Tooltip = "Create a Choreo Graph (.xcg): Steps and the order they run in, in the Navigator's folder")]
        [ContextMenuButton("Create Choreo Graph", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Graph), Priority = 42,
            Validate = nameof(HasProject), Tooltip = "Create a Choreo Graph (.xcg): Steps and the order they run in, in the Navigator's folder")]
        public static void CreateChoreoGraph() => AssetCreate.ChoreoGraph(Folder);

        [ToolValidator]
        public static ToolUsability HasProject() => ProjectService.Assets is not null ? ToolUsability.Usable : ToolUsability.Unusable;
    }

    // Create Step Script...: the Create Script dialog, set up for a Step that gets the slot's type.
    internal static class ChoreoStepScript
    {
        public static void Open(string slotType) => CreateScriptDialog.OpenStep(ChoreoCommands.Folder, slotType);
    }
}
