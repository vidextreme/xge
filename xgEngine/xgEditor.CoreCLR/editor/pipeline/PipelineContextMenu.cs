// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The Pipeline Editor's menus: a feature row (Enable/Disable, Move Up/Down, Move to a gap, Add Feature, Remove
    // Feature), a code row (Hold On/Hold Off, Use Code's State), a gap row (Add Feature) and Add Feature... (the list of
    // creatable feature types). Targets are the view, the driver and the feature, code instance or gap.
    public sealed class PipelineContextMenu : IContextMenuTool
    {
        public string ContextMenuGroup => "Pipeline";

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source is PipelineEditorView.FeatureSource or PipelineEditorView.GapSource or PipelineEditorView.AddSource or PipelineEditorView.CodeSource
            && context.TryGet<PipelineEditorView>(out _) && context.TryGet<PipelineToolDriver>(out _)
                ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Owner is not PipelineEditorView view || context.Targets.OfType<PipelineToolDriver>().FirstOrDefault() is not { } driver)
                return;
            switch (context.Source)
            {
                case PipelineEditorView.FeatureSource when context.Targets.OfType<PipelineFeatureAsset>().FirstOrDefault() is { } feature:
                    FeatureEntries(menu, view, driver, feature);
                    break;
                case PipelineEditorView.CodeSource when context.Targets.OfType<RenderFeatureInstanceInfo>().FirstOrDefault() is { } code:
                    CodeEntries(menu, driver, code);
                    break;
                case PipelineEditorView.GapSource when context.TryGet(out RenderGap gap):
                    AddList(menu, view, driver, gap, null);
                    break;
                default:
                    AddList(menu, view, driver, view.SelectedGap, view.SelectedFeature?.Id);
                    break;
            }
        }

        private static void FeatureEntries(ContextMenu menu, PipelineEditorView view, PipelineToolDriver driver, PipelineFeatureAsset feature)
        {
            string id = feature.Id;
            menu.Item(feature.Enabled ? "Disable Feature" : "Enable Feature", Icon.Eye, () => driver.Edit(id, f => f.Enabled = !f.Enabled),
                tooltip: feature.Enabled ? "Keep it in the pipeline without running it" : "Run it again");
            menu.Separator();
            List<PipelineFeatureAsset> inGap = driver.Draft.InGap(feature.Gap).ToList();
            RenderFeatureTypeInfo? type = PipelineTypes.Find(feature.Type);
            bool canUp = inGap.IndexOf(feature) > 0 || Enum.GetValues<RenderGap>().Any(g => g < feature.Gap && PipelineTypes.Allows(type, g));
            bool canDown = inGap.IndexOf(feature) < inGap.Count - 1 || Enum.GetValues<RenderGap>().Any(g => g > feature.Gap && PipelineTypes.Allows(type, g));
            menu.Item("Move Up", Icon.None, () => driver.StepAcross(id, -1), enabled: canUp, tooltip: "Run it earlier");
            menu.Item("Move Down", Icon.None, () => driver.StepAcross(id, 1), enabled: canDown, tooltip: "Run it later");
            List<ContextMenu.ListItem> gaps = new();
            foreach (RenderGap gap in Enum.GetValues<RenderGap>())
            {
                bool allowed = PipelineTypes.Allows(type, gap);
                gaps.Add(new ContextMenu.ListItem(PipelineEditorView.GapName(gap), Icon.Stack, () => driver.MoveTo(id, gap),
                    allowed && gap != feature.Gap, allowed ? gap == feature.Gap ? "It runs here" : null : "Its type isn't allowed here",
                    AssetIndex.PipelineColor));
            }
            menu.List("Move to", gaps);
            menu.Separator();
            AddList(menu, view, driver, feature.Gap, id);
            menu.Separator();
            menu.Item("Remove Feature", Icon.Trash, () => view.RemoveFeature(driver, feature), tooltip: "Remove it from the pipeline");
        }

        private static void CodeEntries(ContextMenu menu, PipelineToolDriver driver, RenderFeatureInstanceInfo code)
        {
            string key = code.Key;
            bool? stored = driver.Draft.CodeEnabledState(key);
            menu.Item("Hold On", Icon.Eye, () => driver.SetCodeEnabled(key, true), enabled: stored != true,
                tooltip: "Keep it running while this pipeline is active, whatever its code asks");
            menu.Item("Hold Off", Icon.EyeOff, () => driver.SetCodeEnabled(key, false), enabled: stored != false,
                tooltip: "Keep it from running while this pipeline is active, whatever its code asks");
            menu.Item("Use Code's State", Icon.Code, () => driver.SetCodeEnabled(key, null), enabled: stored is not null,
                tooltip: "Let its code turn it on and off again");
        }

        private static void AddList(ContextMenu menu, PipelineEditorView view, PipelineToolDriver driver, RenderGap? gap, string? after)
        {
            List<ContextMenu.ListItem> items = new();
            foreach (RenderFeatureTypeInfo type in PipelineTypes.Creatable)
            {
                string typeId = type.Id;
                bool fits = gap is not RenderGap at || PipelineTypes.Allows(type, at);
                string tip = fits ? $"{type.Id}: runs for {PipelineEditorView.KindsText(type.Views)}" : $"{type.Id}: not allowed in this gap, so it goes to its default gap";
                ComponentIcon icon = PipelineEditorView.TypeIcon(type);
                items.Add(new ContextMenu.ListItem(type.DisplayName, icon.Texture is null ? icon.Icon : Icon.Effects, () =>
                {
                    PipelineFeatureAsset added = after is null && gap is RenderGap target && PipelineTypes.Allows(type, target)
                        ? AddToGap(driver, typeId, target)
                        : driver.Add(typeId, after);
                    view.Select(added);
                }, true, tip, icon.Texture is null ? icon.Color : AssetIndex.PipelineColor));
            }
            if (items.Count == 0)
            {
                menu.Item("Add Feature", Icon.Plus, () => { }, enabled: false, tooltip: "No feature types are registered: build the project's scripts");
                return;
            }
            menu.List("Add Feature", items);
        }

        private static PipelineFeatureAsset AddToGap(PipelineToolDriver driver, string typeId, RenderGap gap)
        {
            PipelineFeatureAsset? last = driver.Draft.InGap(gap).LastOrDefault();
            PipelineFeatureAsset added = driver.Add(typeId, last?.Id);
            if (added.Gap != gap)
                driver.MoveTo(added.Id, gap);
            return added;
        }
    }
}
