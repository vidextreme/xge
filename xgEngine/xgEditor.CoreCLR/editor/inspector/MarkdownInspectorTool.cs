// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // Shows the selected Markdown document (.md) read-only through RichText. The file's text is a MarkdownDriver (kept
    // while the asset stays selected, reloaded when the file changes on disk); each Inspector's RichText layout is a
    // MarkdownViewState. Links to web pages open in the browser, relative links select that asset.
    [InspectorTool("Document", Icon = "MarkdownFile", Priority = 0, Tooltip = "Shows the selected Markdown document")]
    public sealed class MarkdownInspectorTool : IInspectorTool
    {
        public static bool IsMarkdown(string path)
        {
            string extension = Path.GetExtension(path);
            return extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
        }

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ProjectService.Current is not null && IsMarkdown(asset.Path)
                ? ToolUsability.Usable
                : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset && ProjectService.Current is { } project ? new MarkdownDriver(project.Root, asset.Path, ProjectService.Assets?.FullPath(asset.Path)) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            MarkdownDriver? driver = context.Driver as MarkdownDriver;
            driver?.Refresh();
            MarkdownViewState view = context.View.State<MarkdownViewState>();
            using var area = Gui.ScrollArea("##markdown", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));

            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver is not null ? AssetNames.DisplayName(driver.Path) : "Document");
                Gui.FlexibleSpace();
                if (driver is not null && Gui.IconButton("##open", Icon.FolderOpen, 0.0f, Style.Color(StyleColor.Icon)))
                    ShellOpen(driver.FullPath);
                Gui.Tooltip("Open in the default editor");
                context.DrawLock();
            }
            Gui.Space(4.0f);
            if (driver?.Text is not { } text)
            {
                Gui.Label(driver?.Error ?? "This document can't be read.");
                return;
            }

            view.Text.Text = text;
            view.Text.OnGUI("##document", out string? link);
            if (link is not null)
                FollowLink(driver, link);
        }

        private static void FollowLink(MarkdownDriver driver, string link)
        {
            if (link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || link.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || link.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                ShellOpen(link);
                return;
            }
            if (link.StartsWith('#'))
                return;
            string target = link.Split('#')[0];
            if (target.Length == 0)
                return;
            string? path = driver.Resolve(Uri.UnescapeDataString(target));
            if (path is null)
            {
                Debug.LogWarning($"[Document] No asset at {target} (linked from {driver.Path})");
                return;
            }
            Selection.Set(new AssetRef(path));
        }

        private static void ShellOpen(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception e)
            {
                Debug.LogError($"[Document] Could not open {target}: {e.Message}");
            }
        }
    }

    // The text of one Markdown asset. Refresh rereads it when the file's write time changes, at most once a second.
    public sealed class MarkdownDriver : IToolDriver
    {
        private const long RecheckMilliseconds = 1000;

        private readonly string _root;
        private DateTime _writeTime;
        private long _nextCheck;

        // fullPath: where the file is when it isn't under root (kit assets); null = root + path.
        public MarkdownDriver(string root, string path, string? fullPath = null)
        {
            _root = root;
            Path = path;
            FullPath = System.IO.Path.GetFullPath(fullPath ?? System.IO.Path.Combine(root, path));
            Load();
        }

        // Index path ("Assets/..." or "Kits/<id>/...").
        public string Path { get; }
        public string FullPath { get; }
        public string? Text { get; private set; }
        public string? Error { get; private set; }

        public void Refresh()
        {
            long now = Environment.TickCount64;
            if (now < _nextCheck)
                return;
            _nextCheck = now + RecheckMilliseconds;
            DateTime time = File.Exists(FullPath) ? File.GetLastWriteTimeUtc(FullPath) : default;
            if (time != _writeTime)
                Load();
        }

        // The project-relative path of a link target: relative to this document's folder, or to the project root when it
        // starts with Assets/. Null when it leaves the project or names no file.
        public string? Resolve(string target)
        {
            string relative = target.Replace('\\', '/').TrimStart('/');
            string baseFolder = relative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                ? _root
                : System.IO.Path.GetDirectoryName(FullPath) ?? _root;
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(baseFolder, relative));
            string root = System.IO.Path.GetFullPath(_root);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                return null;
            return System.IO.Path.GetRelativePath(root, full).Replace('\\', '/');
        }

        private void Load()
        {
            _writeTime = File.Exists(FullPath) ? File.GetLastWriteTimeUtc(FullPath) : default;
            try
            {
                Text = File.ReadAllText(FullPath).Replace("\r\n", "\n");
                Error = null;
            }
            catch (Exception e)
            {
                Text = null;
                Error = $"Can't read {Path}: {e.Message}";
            }
        }
    }

    // Per-Inspector UI state of the Document tool: the laid-out text.
    public sealed class MarkdownViewState
    {
        public RichText Text { get; } = new();
    }
}
