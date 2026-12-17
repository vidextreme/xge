// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // A .xcf selected in the Navigator: a compact view of the prefab (thumbnail, kind and base, counts, parameters) with
    // Open in Prefab Editor, and its Tags (Apply/Revert when changed). Editing the prefab itself happens in the editor.
    [InspectorTool("Prefab", Icon = "Prefab", Priority = 0, Tooltip = "Shows the selected prefab")]
    public sealed class PrefabInspectorTool : IInspectorTool
    {
        private const float PreviewSize = 96.0f;

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ProjectService.Current is not null && asset.Path.EndsWith(PrefabCreate.Extension, StringComparison.OrdinalIgnoreCase)
                ? ToolUsability.Usable
                : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new PrefabEditorDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            PrefabEditorDriver? driver = context.Driver as PrefabEditorDriver;
            PrefabInspectorViewState view = context.View.State<PrefabInspectorViewState>();
            using var area = Gui.ScrollArea("##prefab_inspector", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));
            if (driver is null)
                return;
            Color32 color = driver.Draft.IsVariant ? PrefabStyle.Variant : PrefabStyle.Prefab;
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##icon", new Vector2(16.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Prefab, new Vector2(8.0f, 9.0f), 14.0f, color);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver.Name);
                Gui.FlexibleSpace();
                if (Gui.IconButton("##open", Icon.Prefab, 0.0f, color))
                    PrefabEditorPanel.Open(driver.Path);
                Gui.Tooltip("Open in the Prefab Editor");
                context.DrawLock();
            }
            using (Gui.Font(FontStyle.Mono))
            {
                Vector2 size = Gui.MeasureText(driver.Path);
                using var path = Gui.Canvas("##path", new Vector2(MathF.Max(MathF.Min(size.x + 4.0f, Gui.AvailableSize.x), 10.0f), 18.0f));
                path.Draw.Text(new Vector2(0.0f, MathF.Round(9.0f - size.y * 0.5f)), Style.Color(StyleColor.TextDim), driver.Path);
            }
            Gui.Tooltip(driver.Path);
            Gui.Space(4.0f);
            if (driver.Error is not null)
            {
                Gui.Label(driver.Error);
                return;
            }

            PrefabResolved current = driver.Resolved;
            using (Gui.Card("##prefab_summary", "Prefab", Icon.Prefab, null, color))
            {
                using (Gui.Horizontal(8.0f))
                {
                    using (var preview = Gui.Canvas("##preview", new Vector2(PreviewSize, PreviewSize)))
                    {
                        Rect rect = Rect.FromXYWH(0.0f, 0.0f, PreviewSize, PreviewSize);
                        preview.Draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), 4.0f);
                        if (ProjectService.Assets?.Index.Entries.FirstOrDefault(e => string.Equals(e.RelPath, driver.Path, StringComparison.OrdinalIgnoreCase)) is { } entry)
                            AssetThumbnails.Draw(preview.Draw, rect, entry, PreviewSize * 0.45f);
                    }
                    PrefabResolved resolved = driver.Resolved;
                    int instances = PrefabInstances.All.Count(i => i.Uses.Contains(driver.Guid));
                    List<(string Text, bool Strong)> lines = new()
                    {
                        (driver.Draft.IsVariant ? $"Variant of {PrefabCache.NameOf(driver.Draft.Base)}" : "Prefab", true),
                        ($"{resolved.Live.Count()} actor(s), {driver.Draft.Instances.Count} nested", false),
                        ($"{current.Parameters.Count} parameter(s), {current.Locked.Count} locked", false),
                        ($"{instances} instance(s) in the open scenes", false),
                    };
                    using var text = Gui.Canvas("##facts", new Vector2(MathF.Max(Gui.AvailableSize.x, 40.0f), PreviewSize));
                    for (int i = 0; i < lines.Count; i++)
                        text.Draw.Text(new Vector2(0.0f, 6.0f + i * 20.0f), lines[i].Strong ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim), lines[i].Text);
                }
                List<string> problems = driver.Problems();
                if (problems.Count > 0)
                {
                    Gui.Label($"{problems.Count} problem(s)");
                    Gui.Tooltip(string.Join("\n", problems));
                }
            }

            if (current.Parameters.Count > 0 || current.Locked.Count > 0)
            {
                Gui.Space(EditorStyle.BarGap);
                using (Gui.Card("##prefab_exposed", "Parameters and Locks", Icon.Star, null, PrefabStyle.Prefab))
                {
                    foreach (PrefabFieldRef parameter in current.Parameters)
                        Gui.PropertyLabel(SerializedProperty.Nicify(parameter.Field), $"parameter · {current.Find(parameter.Target)?.Name ?? parameter.Target}");
                    foreach (PrefabFieldRef locked in current.Locked)
                        Gui.PropertyLabel(SerializedProperty.Nicify(locked.Field), $"locked · {current.Find(locked.Target)?.Name ?? locked.Target}");
                }
            }

            if (ProjectService.Assets is { } assets)
            {
                Gui.Space(EditorStyle.BarGap);
                using (Gui.Card("##prefab_tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                {
                    view.Tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
                    if (driver.Tags.IsDirty)
                    {
                        using (Gui.Horizontal())
                        {
                            Gui.FlexibleSpace();
                            if (Gui.Button("Revert"))
                                driver.Tags.Revert();
                            if (Gui.Button("Apply"))
                                driver.Tags.Apply();
                        }
                    }
                }
            }
        }
    }

    public sealed class PrefabInspectorViewState
    {
        public readonly TagField Tags = new("##prefab_inspector_tags", TagFieldMode.Asset);
    }
}
