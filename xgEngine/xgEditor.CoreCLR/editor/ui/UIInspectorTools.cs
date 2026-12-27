// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // What the selected UI Document holds, and the way into its editor.
    [InspectorTool("UI Document", Icon = nameof(Icon.UIDocument), Priority = 0, Tooltip = "What the selected UI Document holds")]
    public sealed class UIDocumentInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && UIAssetFiles.IsDocument(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) => null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            using ScrollAreaScope area = Gui.ScrollArea("##uidocument", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen || context.Selection.ActiveObject is not AssetRef asset)
                return;
            ChoreoInspectorUI.Header(context, Path.GetFileNameWithoutExtension(asset.Path));
            if (ProjectService.Assets?.GuidOf(asset.Path) is not { } guid || UIAssetReader.Document(guid) is not { } document)
            {
                Gui.Label("This UI Document can't be read.");
                return;
            }
            using (Gui.Card("##document", "UI Document", Icon.UIDocument, null, AssetIndex.UIDocumentColor))
            {
                Gui.PropertyLabel("Elements", document.Elements.Count().ToString());
                Gui.PropertyLabel("Slots", string.Join(", ", document.Slots.Select(s => s.Name)));
                Gui.PropertyLabel("Theme", document.Theme.Length == 0 ? "The project's" : Path.GetFileNameWithoutExtension(ProjectService.Assets.PathOf(document.Theme) ?? "Missing"));
                Gui.PropertyLabel("Scaling", document.Scaling == UIScaling.Scale ? "Scale" : "Fixed Pixels");
                if (ChoreoFields.Buttons("##open", (Icon.UIDocument, "Open in UI Designer", "Same as a double-click in the Navigator", true)) == 0)
                    UIDesignerPanel.Open(asset.Path);
            }
        }
    }

    // What the selected UI Theme holds, and the way into its editor.
    [InspectorTool("UI Theme", Icon = nameof(Icon.UITheme), Priority = 0, Tooltip = "What the selected UI Theme holds")]
    public sealed class UIThemeInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && UIAssetFiles.IsTheme(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) => null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            using ScrollAreaScope area = Gui.ScrollArea("##uitheme", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen || context.Selection.ActiveObject is not AssetRef asset)
                return;
            ChoreoInspectorUI.Header(context, Path.GetFileNameWithoutExtension(asset.Path));
            if (ProjectService.Assets?.GuidOf(asset.Path) is not { } guid || UIAssetReader.Theme(guid) is not { } theme)
            {
                Gui.Label("This UI Theme can't be read.");
                return;
            }
            using (Gui.Card("##theme", "UI Theme", Icon.UITheme, null, AssetIndex.UIThemeColor))
            {
                Gui.PropertyLabel("Based On", theme.BasedOn.Length == 0 ? "None" : Path.GetFileNameWithoutExtension(ProjectService.Assets.PathOf(theme.BasedOn) ?? "Missing"));
                Gui.PropertyLabel("Tokens", theme.Tokens.Count.ToString());
                Gui.PropertyLabel("Styles", theme.Styles.Count.ToString());
                if (ChoreoFields.Buttons("##open", (Icon.UITheme, "Open in UI Theme Editor", "Same as a double-click in the Navigator", true)) == 0)
                    UIThemeEditorPanel.Open(asset.Path);
            }
        }
    }
}
