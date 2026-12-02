// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The selected .xcm material in the Inspector: the Material Editor view's compact layout (tools, preview, shader,
    // property groups and tags behind side tabs), editing the selection's driver.
    [InspectorTool("Material", Icon = "Material", Priority = 0, Tooltip = "The selected material")]
    public sealed class MaterialInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && MaterialAsset.IsMaterial(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new MaterialDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            MaterialEditorView view = context.View.State<MaterialInspectorViewState>().View;
            view.Driver = context.Driver as MaterialDriver;
            view.OnCompactGUI(context.DrawLock);
        }
    }

    // Per-Inspector state of the Material tool: its own Material Editor view (preview, pickers, folds, tab).
    public sealed class MaterialInspectorViewState : IDisposable
    {
        public readonly MaterialEditorView View = new("material_inspector");

        public MaterialInspectorViewState()
        {
            View.SavedAs += path => Selection.Set(new AssetRef(path));
        }

        public void Dispose() => View.Dispose();
    }
}
