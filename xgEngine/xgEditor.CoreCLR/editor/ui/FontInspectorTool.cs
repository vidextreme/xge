// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The settings of one font asset as a draft. Apply writes the .xmd, which builds the font again.
    public sealed class FontImportDriver : IAssetDriver
    {
        public FontImportDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            AssetDrafts.Add(this);
        }

        public string Path { get; }
        public string? Error { get; private set; }
        public long FileSize { get; private set; }
        public FontSettings Saved { get; private set; } = new(string.Empty, FontLetters.Automatic);
        public FontSettings Draft { get; set; } = new(string.Empty, FontLetters.Automatic);
        public TagDraft Tags { get; }

        public bool HasPendingChanges => Error is null && Draft != Saved || Tags.IsDirty;

        // Why these settings can't be used, or null.
        public string? Problem(FontSettings settings) => settings.Bold.Length == 0 ? null
            : string.Equals(settings.Bold, ProjectService.Assets?.GuidOf(Path), StringComparison.OrdinalIgnoreCase) ? "A font can't be its own bold font"
            : ProjectService.Assets?.PathOf(settings.Bold) is not { } bold ? "The bold font is missing"
            : FontAssets.IsFont(bold) ? null : "The bold font isn't a font";

        public void Apply()
        {
            Tags.Apply();
            if (Error is not null || Draft == Saved || ProjectService.Assets is not { } assets)
                return;
            if (Problem(Draft) is { } problem)
            {
                Debug.LogWarning($"[Inspector] {Path} isn't saved: {problem}");
                return;
            }
            try
            {
                var process = AssetMetaStore.Read(assets.FullPath(Path)).ProcessSettings;
                Draft.WriteTo(process);
                if (!assets.SetProcessSettings(Path, process))
                    return;
                Saved = Draft;
                AssetDrafts.Saved(Path, this);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Inspector] Could not save the settings of {Path}: {e.Message}");
            }
        }

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => Error is null ? UndoState.Write(UndoContent(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state) => Draft = FontSettings.From(UndoState.Read(state, Tags));

        private string UndoContent()
        {
            System.Text.Json.Nodes.JsonObject content = new();
            Draft.WriteTo(content);
            return content.ToJsonString();
        }

        public void Revert()
        {
            Tags.Revert();
            Draft = Saved;
        }

        public void Reload() => Load();

        public void Dispose() => AssetDrafts.Remove(this);

        private void Load()
        {
            try
            {
                string full = ProjectService.Assets?.FullPath(Path) ?? Path;
                Saved = Draft = FontSettings.From(AssetMetaStore.Read(full).ProcessSettings);
                FileSize = new FileInfo(full).Length;
                Error = FontAssets.Problem(File.ReadAllBytes(full));
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
            {
                Error = e.Message;
            }
        }
    }

    // The selected font's bold font and how its letters are kept.
    [InspectorTool("Font", Icon = nameof(Icon.Font), Priority = 0, Tooltip = "How the selected font is used by the game's UI")]
    public sealed class FontInspectorTool : IInspectorTool
    {
        private readonly AssetPicker _bold = new();

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && FontAssets.IsFont(asset.Path) && !EngineAssets.IsEnginePath(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) => selection.ActiveObject is AssetRef asset ? new FontImportDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            using ScrollAreaScope area = Gui.ScrollArea("##font", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen || context.Driver is not FontImportDriver driver)
                return;
            ChoreoInspectorUI.Header(context, Path.GetFileNameWithoutExtension(driver.Path));
            if (driver.Error is { } error)
            {
                Gui.Label(error);
                return;
            }
            FontSettings settings = driver.Draft;
            using (Gui.Card("##settings", "Font", Icon.Font, null, Style.Color(StyleColor.Icon)))
            {
                string bold = settings.Bold;
                if (_bold.Field("bold", "Bold font", FontAssets.ItemKind, ref bold))
                    settings = settings with { Bold = bold };
                Gui.Tooltip("What Bold text is written with. None = this font");
                settings = Letters(settings);
                Gui.PropertyLabel("Size", $"{Math.Max(1, driver.FileSize / 1024)} KB");
                if (driver.Problem(settings) is { } problem)
                    Gui.Label(problem);
            }
            driver.Draft = settings;
            if (!driver.HasPendingChanges)
                return;
            Gui.Space(2.0f);
            using (Gui.Card("##pending", "Unapplied changes", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
                switch (ChoreoFields.Buttons("##actions", (Icon.None, "Revert", "Back to the saved settings", true), (Icon.None, "Apply", "Saves them and builds the font again", driver.Problem(settings) is null)))
                {
                    case 0:
                        driver.Revert();
                        break;
                    case 1:
                        driver.Apply();
                        break;
                }
        }

        private static FontSettings Letters(FontSettings settings)
        {
            int index = (int)settings.Letters;
            if (Gui.Combo("Letters", ref index, ["Automatic", "Bitmap", "Distance field"], InfoCards.Letters))
                settings = settings with { Letters = (FontLetters)index };
            Gui.Tooltip("How the letters are stored and drawn");
            return settings;
        }
    }
}
