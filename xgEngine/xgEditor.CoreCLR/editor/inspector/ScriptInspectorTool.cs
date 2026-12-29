// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Shows the selected script (.cs) or shader (.hlsl) read-only, coloured and selectable through the CodePreview the
    // Create Script dialog uses, with line numbers, plus a Tags card (a draft, written on Apply; Add Component searches
    // components by their script's tags). The text comes from a MarkdownDriver (any text file: kept while the asset stays
    // selected, reloaded when the file changes on disk); each Inspector keeps its own CodePreview.
    [InspectorTool("Script", Icon = "CSharpFile", Priority = 0, Tooltip = "Shows the selected script or shader")]
    public sealed class ScriptInspectorTool : IInspectorTool
    {
        private const float ActionRowHeight = 22.0f;
        private static readonly bool _applyHook = Environment.GetEnvironmentVariable("XG_UI_TEST_SCRIPT_TAGS_APPLY") == "1";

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
            selection.ActiveObject is AssetRef asset && ProjectService.Current is { } project ? new ScriptDriver(project.Root, asset.Path, ProjectService.Assets?.FullPath(asset.Path)) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            ScriptDriver? script = context.Driver as ScriptDriver;
            MarkdownDriver? driver = script?.File;
            driver?.Refresh();
            ScriptViewState view = context.View.State<ScriptViewState>();
            view.Show(script);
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
            if (script is not null && ProjectService.Assets is { } assets)
            {
                using (Gui.Card("##tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                    view.Tags.OnDraftGUI(assets.Tags, assets.Index, script.Tags);
                if (script.HasPendingChanges)
                    DrawPending(script, view);
                Gui.Space(2.0f);
            }
            view.Code.Draw("##code", text, new Vector2(0.0f, 0.0f));
        }

        private static void DrawPending(ScriptDriver script, ScriptViewState view)
        {
            Gui.Space(2.0f);
            using (Gui.Card("##pending", "Unapplied changes", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
            {
                float width = MathF.Max(Gui.AvailableSize.x, 90.0f);
                float cell = width * 0.5f;
                using var canvas = Gui.Canvas("##pending_actions", new Vector2(width, ActionRowHeight));
                bool revert = ToggleButton.Draw(canvas.Draw, "##revert", Rect.FromXYWH(1.0f, 0.0f, cell - 2.0f, ActionRowHeight), Icon.None, null, "Revert", null, null, false, true, ToggleDot.None).Clicked();
                bool apply = ToggleButton.Draw(canvas.Draw, "##apply", Rect.FromXYWH(cell + 1.0f, 0.0f, cell - 2.0f, ActionRowHeight), Icon.None, null, "Apply", null, null, false, true, ToggleDot.None).Clicked();
                if (_applyHook && ++view.HookFrames == 60)
                {
                    apply = true;
                    Debug.Log($"[Debug] Script tags apply hook: {script.File.Path}");
                }
                if (revert)
                    script.Revert();
                else if (apply)
                    script.Apply();
            }
        }

        private static string Size(string path)
        {
            long bytes = File.Exists(path) ? new FileInfo(path).Length : 0;
            return bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:0.0} KB";
        }
    }

    // The selected script: its text (MarkdownDriver) and a draft of its user tags, written on Apply.
    public sealed class ScriptDriver : IToolDriver, IUnsavedDraft
    {
        public ScriptDriver(string root, string path, string? fullPath)
        {
            File = new MarkdownDriver(root, path, fullPath);
            Tags = new TagDraft(() => File.Path);
            UnsavedChanges.Add(this);
        }

        public string Path => File.Path;

        public MarkdownDriver File { get; }
        public TagDraft Tags { get; }

        public bool HasPendingChanges => Tags.IsDirty;

        public void Apply() => Tags.Apply();

        public void Revert() => Tags.Revert();

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => UndoState.Write("{}", Tags);

        void IUndoDraft.RestoreUndo(string state) => UndoState.Read(state, Tags);

        public void Dispose() => UnsavedChanges.Remove(this);
    }

    // Per-Inspector UI state of the Script tool: the code view and its selection, and the tag field.
    public sealed class ScriptViewState
    {
        private ScriptDriver? _shown;

        public CodePreview Code { get; } = new(true) { LineNumbers = true, TopShadow = true };
        public TagField Tags { get; } = new("##script_tags", TagFieldMode.Asset);
        public int HookFrames;

        public void Show(ScriptDriver? driver)
        {
            if (ReferenceEquals(driver, _shown))
                return;
            _shown = driver;
            Tags.Reset(false);
        }
    }
}
