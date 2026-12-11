// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Shows the selected script (.cs) or shader (.hlsl) read-only, coloured and selectable through the CodePreview the
    // Create Script dialog uses, with line numbers. The text comes from a MarkdownDriver (any text file: kept while the
    // asset stays selected, reloaded when the file changes on disk); each Inspector keeps its own CodePreview.
    [InspectorTool("Script", Icon = "CSharpFile", Priority = 0, Tooltip = "Shows the selected script or shader")]
    public sealed class ScriptInspectorTool : IInspectorTool
    {
        public static bool IsScript(string path)
        {
            string extension = Path.GetExtension(path);
            return extension.Equals(".cs", StringComparison.OrdinalIgnoreCase) || extension.Equals(".hlsl", StringComparison.OrdinalIgnoreCase);
        }

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ProjectService.Current is not null && IsScript(asset.Path)
                ? ToolUsability.Usable
                : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset && ProjectService.Current is { } project ? new MarkdownDriver(project.Root, asset.Path, ProjectService.Assets?.FullPath(asset.Path)) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            MarkdownDriver? driver = context.Driver as MarkdownDriver;
            driver?.Refresh();
            ScriptViewState view = context.View.State<ScriptViewState>();
            using var area = Gui.ScrollArea("##script", default, ScrollAreaFlags.Padded | ScrollAreaFlags.NoScrollbars);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, avail.y + 6.0f)), Style.Color(StyleColor.HeaderBg));

            bool shader = driver is not null && driver.Path.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase);
            using (Gui.Horizontal(6.0f))
            {
                Color32 tint = shader ? AssetIndex.ShaderColor : Style.Color(StyleColor.IconData);
                using (var icon = Gui.Canvas("##icon", new Vector2(18.0f, 18.0f)))
                    icon.Draw.Icon(shader ? Icon.ShaderFile : Icon.CSharpFile, new Vector2(9.0f, 9.0f), 18.0f, tint);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver is not null ? AssetNames.DisplayName(driver.Path) : "Script");
                Gui.FlexibleSpace();
                if (driver is not null && Gui.IconButton("##open", Icon.Code, 0.0f, Style.Color(StyleColor.Icon)))
                    ScriptEditor.Open(driver.FullPath);
                Gui.Tooltip("Open in the script editor");
                context.DrawLock();
            }
            if (driver?.Text is not { } text)
            {
                Gui.Space(4.0f);
                Gui.Label(driver?.Error ?? "This file can't be read.");
                return;
            }
            string details = $"{driver.Path}  ·  {view.Code.LineCount} lines  ·  {Size(driver.FullPath)}";
            float lineHeight = MathF.Ceiling(Gui.MeasureText("Ag").y);
            using (var meta = Gui.Canvas("##details", new Vector2(MathF.Max(Gui.AvailableSize.x, 1.0f), lineHeight)))
                meta.Draw.Text(new Vector2(0.0f, 0.0f), Style.Color(StyleColor.TextDim), details);
            Gui.Tooltip(details);
            Gui.Space(2.0f);
            view.Code.Draw("##code", text, new Vector2(0.0f, 0.0f));
        }

        private static string Size(string path)
        {
            long bytes = File.Exists(path) ? new FileInfo(path).Length : 0;
            return bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:0.0} KB";
        }
    }

    // Per-Inspector UI state of the Script tool: the code view and its selection.
    public sealed class ScriptViewState
    {
        public CodePreview Code { get; } = new(true) { LineNumbers = true, TopShadow = true };
    }
}
