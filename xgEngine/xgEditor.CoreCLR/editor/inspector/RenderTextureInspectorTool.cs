// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The selected render texture asset (.xrt): its size and update mode as a draft (Apply writes the file and rebuilds
    // it), and its live GPU texture (the engine's "texture" resource of the asset), which a camera renders into.
    public sealed class RenderTextureDriver : IToolDriver, IUnsavedDraft
    {
        private ResourceHandle _texture;

        public RenderTextureDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            UnsavedChanges.Add(this);
        }

        public string Path { get; }
        public RenderTextureAsset Saved { get; private set; } = new();
        public RenderTextureAsset Draft { get; set; } = new();
        public string? Error { get; private set; }

        public bool HasPendingChanges => Error is null && (!Draft.SameAs(Saved) || Tags.IsDirty);

        // Unsaved edits to the asset's user tags.
        public TagDraft Tags { get; }

        public void Apply()
        {
            if (Error is not null || ProjectService.Assets is not { } assets)
                return;
            Tags.Apply();
            if (Draft.SameAs(Saved))
                return;
            string full = assets.FullPath(Path);
            RenderTextureAsset written = Draft.Clone();
            try
            {
                if (File.Exists(full))
                    written.Meta = RenderTextureAsset.Read(full).Meta ?? written.Meta;
                written.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Debug.LogError($"[RenderTextures] Could not save {Path}: {e.Message}");
                return;
            }
            Saved = written.Clone();
            Draft = written.Clone();
            assets.RequestBuild(Path);
            Debug.Log($"[RenderTextures] Saved {Path} ({written.Width} x {written.Height}, {RenderTextureAsset.UpdateLabel(written.Update)})");
        }

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => Error is null ? UndoState.Write(Draft.ContentJSON(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state)
        {
            JsonObject? meta = Draft.Meta;
            Draft = RenderTextureAsset.Parse(UndoState.Read(state, Tags).ToJsonString());
            Draft.Meta = meta;
        }

        public void Revert()
        {
            Tags.Revert();
            Draft = Saved.Clone();
        }

        // The render texture's GPU texture once the asset is built and loaded (Ready), else false.
        public bool TryGetTexture(out TextureInfo info)
        {
            info = default;
            if (_texture.Value != 0 && Resources.IsStale(_texture))
            {
                Resources.Release(_texture);
                _texture = default;
            }
            if (_texture.Value == 0)
            {
                uint type = Resources.FindType(Resources.TextureType);
                if (type == 0 || ProjectService.Assets?.GuidOf(Path) is not string guid || !ResourceID.TryParse(guid, out ResourceID id))
                    return false;
                _texture = Resources.Acquire(type, id);
            }
            return Resources.GetState(_texture) == ResourceState.Ready && Resources.GetTexture(_texture, out info);
        }

        public void Dispose()
        {
            UnsavedChanges.Remove(this);
            if (_texture.Value != 0)
                Resources.Release(_texture);
            _texture = default;
        }

        private void Load()
        {
            try
            {
                Saved = RenderTextureAsset.Read(ProjectService.Assets?.FullPath(Path) ?? Path);
                Draft = Saved.Clone();
                Error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Error = e.Message;
            }
        }
    }

    // Per-Inspector UI state of the Render Texture tool.
    public sealed class RenderTextureViewState
    {
        private RenderTextureDriver? _shown;

        public TagField Tags { get; } = new("##render_texture_tags", TagFieldMode.Asset);

        public void Show(RenderTextureDriver? driver)
        {
            if (ReferenceEquals(driver, _shown))
                return;
            _shown = driver;
            Tags.Reset(false);
        }
    }

    // Size and update mode of the selected render texture, with a live preview of what its camera rendered.
    [InspectorTool("Render Texture", Icon = "Camera", Priority = 0, Tooltip = "Size and update mode of the selected render texture")]
    public sealed class RenderTextureInspectorTool : IInspectorTool
    {
        private const float PreviewHeight = 160.0f;
        private const float ActionRowHeight = 22.0f;
        private static readonly RenderTextureUpdate[] _updates = { RenderTextureUpdate.WhenRead, RenderTextureUpdate.EveryFrame, RenderTextureUpdate.Once };
        private static readonly string[] _updateLabels = _updates.Select(RenderTextureAsset.UpdateLabel).ToArray();
        private static readonly string[] _sizes = { "64", "128", "256", "512", "1024", "2048", "4096" };

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && RenderTextureAsset.IsRenderTexture(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new RenderTextureDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            RenderTextureViewState view = context.View.State<RenderTextureViewState>();
            RenderTextureDriver? driver = context.Driver as RenderTextureDriver;
            view.Show(driver);
            using var area = Gui.ScrollArea("##render_texture", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));

            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver is not null ? AssetNames.DisplayName(driver.Path) : "Render Texture");
                Gui.FlexibleSpace();
                context.DrawLock();
            }
            Gui.Space(2.0f);
            if (driver is null || driver.Error is not null)
            {
                Gui.Label(driver?.Error ?? "This render texture can't be read.");
                return;
            }

            RenderTextureAsset draft = driver.Draft;
            Color32 iconColor = Style.Color(StyleColor.Icon);
            using (Gui.Card("##target", "Target", Icon.Image, null, iconColor))
            {
                int width = draft.Width;
                if (Gui.Field("Width", ref width, 1.0f))
                    draft.Width = RenderTextureAsset.ClampSize(width);
                int height = draft.Height;
                if (Gui.Field("Height", ref height, 1.0f))
                    draft.Height = RenderTextureAsset.ClampSize(height);
                int preset = Array.IndexOf(_sizes, draft.Width == draft.Height ? draft.Width.ToString() : string.Empty);
                if (Gui.Combo("Square size", ref preset, _sizes))
                    draft.Width = draft.Height = int.Parse(_sizes[preset]);
                Gui.PropertyLabel("Format", "RGBA8 sRGB, with a depth buffer");
                Gui.PropertyLabel("Memory", FormatSize(draft.ByteSize));
            }
            Gui.Space(2.0f);

            using (Gui.Card("##update", "Update", Icon.Clock, null, iconColor))
            {
                int update = Array.IndexOf(_updates, draft.Update);
                if (Gui.Combo("Update mode", ref update, _updateLabels))
                    draft.Update = _updates[Math.Max(update, 0)];
                Gui.Tooltip("When Read: only in frames where a drawn material or the UI samples it. Every Frame: always. Once: the first frame its camera is known");
            }
            Gui.Space(2.0f);

            using (Gui.Card("##preview", "Preview", Icon.Camera, null, iconColor))
            {
                bool ready = driver.TryGetTexture(out TextureInfo info);
                float width = MathF.Max(Gui.AvailableSize.x, 64.0f);
                using (var canvas = Gui.Canvas("##render_texture_preview", new Vector2(width, PreviewHeight)))
                {
                    canvas.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, PreviewHeight), Style.Color(StyleColor.SegmentBg), 3.0f);
                    if (ready && info.Width > 0 && info.Height > 0)
                    {
                        float scale = MathF.Min((width - 8.0f) / info.Width, (PreviewHeight - 8.0f) / info.Height);
                        float w = info.Width * scale;
                        float h = info.Height * scale;
                        canvas.Draw.ExternalImage(info.TextureId, Rect.FromXYWH((width - w) * 0.5f, (PreviewHeight - h) * 0.5f, w, h));
                    }
                }
                Gui.Label(ready ? $"{info.Width} x {info.Height}, shown live" : "Not built yet");
                Gui.Label("A camera draws into it when its Target is Render Texture.");
            }
            Gui.Space(2.0f);

            using (Gui.Card("##tags", "Tags", Icon.Tag, null, iconColor))
            {
                if (ProjectService.Assets is { } assets)
                    view.Tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
            }

            if (!driver.HasPendingChanges)
                return;
            Gui.Space(2.0f);
            using (Gui.Card("##pending", "Unapplied changes", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
                DrawPendingActions(driver);
        }

        private static void DrawPendingActions(RenderTextureDriver driver)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 90.0f);
            float cell = width * 0.5f;
            using var canvas = Gui.Canvas("##pending_actions", new Vector2(width, ActionRowHeight));
            bool revert = ToggleButton.Draw(canvas.Draw, "##revert", Rect.FromXYWH(1.0f, 0.0f, cell - 2.0f, ActionRowHeight), Icon.None, null, "Revert", null, null, false, true, ToggleDot.None).Clicked();
            bool apply = ToggleButton.Draw(canvas.Draw, "##apply", Rect.FromXYWH(cell + 1.0f, 0.0f, cell - 2.0f, ActionRowHeight), Icon.None, null, "Apply", null, null, false, true, ToggleDot.None).Clicked();
            if (revert)
                driver.Revert();
            else if (apply)
                driver.Apply();
        }

        private static string FormatSize(long bytes) =>
            bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024.0):F1} MB" : $"{Math.Max(1, bytes / 1024)} KB";
    }
}
