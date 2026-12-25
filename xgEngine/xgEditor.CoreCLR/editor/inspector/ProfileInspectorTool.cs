// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The selected settings profile (.xpp) as a draft: Apply writes the file and rebuilds it, so every volume using it
    // picks up the new overrides.
    public sealed class ProfileDriver : IToolDriver, IUnsavedDraft
    {
        public ProfileDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            UnsavedChanges.Add(this);
        }

        public string Path { get; }
        public ProfileAsset Saved { get; private set; } = new();
        public ProfileAsset Draft { get; set; } = new();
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
            ProfileAsset written = Draft.Clone();
            try
            {
                if (File.Exists(full))
                    written.Meta = ProfileAsset.Read(full).Meta ?? written.Meta;
                written.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Debug.LogError($"[Profiles] Could not save {Path}: {e.Message}");
                return;
            }
            Saved = written.Clone();
            Draft = written.Clone();
            assets.RequestBuild(Path);
            Debug.Log($"[Profiles] Saved {Path} ({written.OverrideCount} override(s) of {written.Features.Count} feature type(s))");
        }

        public void Revert()
        {
            Tags.Revert();
            Draft = Saved.Clone();
        }

        public void Dispose() => UnsavedChanges.Remove(this);

        private void Load()
        {
            try
            {
                Saved = ProfileAsset.Read(ProjectService.Assets?.FullPath(Path) ?? Path);
                Draft = Saved.Clone();
                Error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Error = e.Message;
            }
        }
    }

    // Per-Inspector UI state of the Profile tool.
    public sealed class ProfileViewState
    {
        private ProfileDriver? _shown;

        public TagField Tags { get; } = new("##profile_tags", TagFieldMode.Asset);

        public void Show(ProfileDriver? driver)
        {
            if (ReferenceEquals(driver, _shown))
                return;
            _shown = driver;
            Tags.Reset(false);
        }
    }

    // The overrides of the selected settings profile: a card per render feature type, each setting with its type's
    // default until it is edited (marked *), right-click a row to drop its override.
    [InspectorTool("Profile", Icon = "Lighting", Priority = 0, Tooltip = "Render feature settings the selected profile overrides")]
    public sealed class ProfileInspectorTool : IInspectorTool
    {
        private const float ActionRowHeight = 22.0f;

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ProfileAsset.IsProfile(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new ProfileDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            ProfileViewState view = context.View.State<ProfileViewState>();
            ProfileDriver? driver = context.Driver as ProfileDriver;
            view.Show(driver);
            using var area = Gui.ScrollArea("##profile", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));

            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver is not null ? AssetNames.DisplayName(driver.Path) : "Profile");
                Gui.FlexibleSpace();
                context.DrawLock();
            }
            Gui.Space(2.0f);
            if (driver is null || driver.Error is not null)
            {
                Gui.Label(driver?.Error ?? "This profile can't be read.");
                return;
            }

            ProfileAsset draft = driver.Draft;
            List<RenderFeatureTypeInfo> types = RenderFeatures.GetTypes();
            Color32 iconColor = Style.Color(StyleColor.Icon);
            using (Gui.Card("##profile_summary", "Overrides", Icon.Lighting, null, AssetIndex.ProfileColor))
            {
                Gui.Label(draft.OverrideCount == 0 ? "No overrides yet: add a feature type, then edit its settings."
                    : $"{draft.OverrideCount} setting(s) of {draft.Features.Count} feature type(s)");
                List<RenderFeatureTypeInfo> addable = types.Where(t => t.Settings.Count > 0 && draft.Find(t.Id) is null).ToList();
                string[] choices = new[] { "Choose..." }.Concat(addable.Select(t => $"{t.DisplayName} ({t.Id})")).ToArray();
                int choice = 0;
                using (Gui.Disabled(addable.Count == 0))
                {
                    if (Gui.Combo("Add Feature Type", ref choice, choices) && choice > 0)
                        draft.GetOrAdd(addable[choice - 1].Id);
                }
                Gui.Tooltip(addable.Count == 0 ? "Every registered feature type with settings is in this profile" : "Adds a card for a render feature type's settings");
            }

            string? remove = null;
            foreach (ProfileFeature feature in draft.Features)
            {
                Gui.Space(2.0f);
                RenderFeatureTypeInfo? type = types.Find(t => t.Id == feature.Type);
                if (DrawFeature(feature, type))
                    remove = feature.Type;
            }
            if (remove is not null && draft.Find(remove) is { } removed)
                draft.Features.Remove(removed);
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

        // Returns true when the feature type should be removed from the profile.
        private static bool DrawFeature(ProfileFeature feature, RenderFeatureTypeInfo? type)
        {
            ComponentIcon icon = PipelineEditorView.TypeIcon(type);
            using var card = Gui.Card("##feature_" + feature.Type, type?.DisplayName ?? feature.Type, icon.Icon, icon.Texture, icon.Color);
            bool remove = Gui.TakeCardRightClick();
            Gui.PropertyLabel("Type", feature.Type);
            if (type is null)
            {
                Gui.Label("The type isn't registered, so its overrides are kept as they are:");
                foreach (ProfileOverride entry in feature.Overrides)
                    Gui.PropertyLabel(entry.Setting, string.Join(", ", entry.Value.Select(v => v.ToString("0.###"))));
            }
            else
            {
                Span<float> values = stackalloc float[4];
                string? reset = null;
                foreach (RenderFeatureSettingInfo setting in type.Settings)
                {
                    ProfileOverride? own = feature.Find(setting.Name);
                    float[] shown = own?.Value ?? RenderFeatures.GetTypeDefault(type.Handle, setting) ?? new float[Math.Max((int)(setting.Size / 4), 1)];
                    int count = Math.Clamp((int)(setting.Size / 4), 1, 4);
                    for (int i = 0; i < count; i++)
                        values[i] = i < shown.Length ? shown[i] : 0.0f;
                    Span<float> slice = values[..count];
                    if (DrawSetting(own is not null ? setting.DisplayName + " *" : setting.DisplayName, setting, slice))
                    {
                        float[] value = slice.ToArray();
                        if (own is not null)
                            own.Value = value;
                        else
                            feature.Overrides.Add(new ProfileOverride(setting.Name, value));
                    }
                    if (Gui.TakeRowRightClick() && own is not null)
                        reset = setting.Name;
                    Gui.Tooltip(own is not null ? $"{setting.Name} is overridden (*); right-click the row to drop the override"
                        : $"{setting.Name} shows the type's default; edit it to override it");
                }
                if (reset is not null)
                    feature.Overrides.RemoveAll(o => o.Setting == reset);
            }
            Gui.Space(2.0f);
            if (Gui.Button("Remove Feature Type"))
                remove = true;
            Gui.Tooltip("Drops every override of this feature type (also: right-click the card header)");
            return remove;
        }

        private static bool DrawSetting(string label, RenderFeatureSettingInfo setting, Span<float> slice)
        {
            switch (setting.Type)
            {
                case RenderSettingType.Bool:
                {
                    bool on = slice[0] != 0.0f;
                    if (!Gui.Checkbox(label, ref on))
                        return false;
                    slice[0] = on ? 1.0f : 0.0f;
                    return true;
                }
                case RenderSettingType.Int:
                {
                    NumberFieldStyle style = setting.Min < setting.Max ? NumberFieldStyle.Ranged(setting.Min, setting.Max) : default;
                    style.Flags |= NumberFieldFlags.Integer;
                    bool changed = Gui.Field(label, slice, style);
                    slice[0] = MathF.Round(slice[0]);
                    return changed;
                }
                case RenderSettingType.Color:
                {
                    NumberFieldStyle style = NumberFieldStyle.Ranged(0.0f, setting.Max > setting.Min ? setting.Max : 1.0f, "r,g,b,a");
                    style.Flags |= NumberFieldFlags.Color;
                    return Gui.Field(label, slice, style);
                }
                default:
                {
                    string? tags = slice.Length switch { 2 => "x,y", 3 => "x,y,z", 4 => "x,y,z,w", _ => null };
                    NumberFieldStyle style = setting.Min < setting.Max ? NumberFieldStyle.Ranged(setting.Min, setting.Max, tags) : NumberFieldStyle.Tagged(tags);
                    return Gui.Field(label, slice, style);
                }
            }
        }

        private static void DrawPendingActions(ProfileDriver driver)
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
    }
}
