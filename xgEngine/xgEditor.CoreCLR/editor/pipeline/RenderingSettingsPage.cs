// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Rendering: which render pipelines (.xgp) the project runs (a default, plus optional Scene and Game ones), the project's
    // default mood, the quality tier, the 3D resolution and the pipeline variant budget (ProjectSettings/Rendering.json). PipelineRuntime applies them.
    // The Textures card edits the active build profile's file.
    [ProjectSettingsPage("Rendering", Icon = "Effects", Priority = 20, Id = PipelineRuntime.SettingsId, Tooltip = "Render pipelines, the default mood, the quality tier, the pipeline budget and textures")]
    internal sealed class RenderingSettingsPage : ISettingsPage
    {
        private static readonly string[] _tiers = { "Low", "Medium", "High" };
        private static readonly string[] _resolutions = { "Automatic", "Full", "Half" };
        private static readonly string[] _atlases = { "Off", "2048 (16 MB)", "4096 (64 MB)" };
        private static readonly string[] _resolutionNames = { "1024 (4 MB)", "2048 (16 MB)", "4096 (64 MB)" };
        private static readonly int[] _shadowSizes = { 1024, 2048, 4096 };
        private static readonly int[] _atlasSizes = { 0, 2048, 4096 };

        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label) : base(path) => Label = label;

            public string Label { get; }
            public readonly AssetPicker Default = new();
            public readonly AssetPicker Scene = new();
            public readonly AssetPicker Game = new();
            public readonly AssetPicker Mood = new();

            // Edited texture settings by the profile's guid, so another profile can be made active before Apply.
            public readonly Dictionary<string, (ProfileCompression Compression, TextureScale Downscale)> Textures = new();

            public override bool HasPendingChanges => base.HasPendingChanges || PendingTextures.Any();

            // Edits that differ from their profile.
            private IEnumerable<string> PendingTextures => Textures.Where(t => ProfileOf(t.Key) is { } profile && t.Value != (profile.Compression, profile.Downscale)).Select(t => t.Key);

            private static BuildProfile? ProfileOf(string guid) => BuildProfiles.Current?.Entries.FirstOrDefault(e => e.Profile.Guid == guid)?.Profile;

            public override string? CaptureUndo()
            {
                if (base.CaptureUndo() is not { } file)
                    return null;
                JsonObject textures = new();
                foreach (BuildProfile profile in BuildProfiles.Current?.Entries.Select(e => e.Profile) ?? Enumerable.Empty<BuildProfile>())
                    textures[profile.Guid] = new JsonObject { ["compression"] = (int)TexturesOf(profile).Compression, ["downscale"] = (int)TexturesOf(profile).Downscale };
                return new JsonObject { ["file"] = JsonNode.Parse(file), ["textures"] = textures }.ToJsonString();
            }

            public override void RestoreUndo(string state)
            {
                JsonObject root = JsonNode.Parse(state)!.AsObject();
                base.RestoreUndo(root["file"]!.ToJsonString());
                foreach ((string guid, JsonNode? value) in root["textures"]!.AsObject())
                    if (ProfileOf(guid) is { } profile)
                        SetTextures(profile, (ProfileCompression)value!["compression"]!.GetValue<int>(), (TextureScale)value["downscale"]!.GetValue<int>());
            }

            public (ProfileCompression Compression, TextureScale Downscale) TexturesOf(BuildProfile profile) =>
                Textures.TryGetValue(profile.Guid, out var edited) ? edited : (profile.Compression, profile.Downscale);

            public void SetTextures(BuildProfile profile, ProfileCompression compression, TextureScale downscale)
            {
                if ((compression, downscale) == (profile.Compression, profile.Downscale))
                    Textures.Remove(profile.Guid);
                else
                    Textures[profile.Guid] = (compression, downscale);
            }

            public override void Apply()
            {
                if (base.HasPendingChanges)
                {
                    base.Apply();
                    PipelineRuntime.ReloadSettings();
                }
                foreach ((string guid, (ProfileCompression compression, TextureScale downscale)) in Textures.ToList())
                    if (BuildProfiles.Current?.Entries.FirstOrDefault(e => e.Profile.Guid == guid) is not { } entry || BuildProfiles.SaveChange(entry, p => (p.Compression, p.Downscale) = (compression, downscale)))
                        Textures.Remove(guid);
            }

            public override void Revert()
            {
                base.Revert();
                Textures.Clear();
            }
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Shared);
            return new Driver(path, context.Relative(path));
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            SettingsFile file = driver.File;
            SettingsCard pipelines = new SettingsCard("Pipelines", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.Effects,
                Description = "Each view kind runs the features of one pipeline asset. Scene and Game fall back to the default.",
            }
                .Add(PipelineSetting(file, driver.Default, PipelineRuntime.DefaultKey, "Default Pipeline", "The pipeline every view runs unless Scene or Game names another"))
                .Add(PipelineSetting(file, driver.Scene, PipelineRuntime.SceneKey, "Scene Pipeline", "The Scene panel's pipeline (none = the default)"))
                .Add(PipelineSetting(file, driver.Game, PipelineRuntime.GameKey, "Game Pipeline", "The Game panel's and the game's pipeline (none = the default)"));
            SettingsCard moods = new SettingsCard("Moods", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.Lighting,
                Description = "The look every scene starts from. Scenes and Mood Zones lay their own moods over it.",
            }
                .Add(AssetSetting(file, driver.Mood, PipelineRuntime.MoodKey, "Default Mood", "mood", "The mood under all others (none = the engine's values and the pipeline's defaults)", "mood look environment fog exposure ambient sky tonemap"));
            SettingsCard quality = new SettingsCard("Quality", SettingsScope.Shared, driver.Label) { Icon = Icon.Stats }
                .Add(new Setting(PipelineRuntime.TierKey, "Quality Tier", () =>
                {
                    int index = (int)PipelineRuntime.ParseTier(file.GetString(PipelineRuntime.TierKey, "high"));
                    if (Gui.Combo("Quality Tier", ref index, _tiers))
                        file.Set(PipelineRuntime.TierKey, _tiers[index].ToLowerInvariant());
                    Gui.Tooltip("Features below their minimum tier don't run, and tier overrides apply");
                }) { Tooltip = "The tier the renderer runs at", Keywords = "quality tier low medium high" })
                .Add(new Setting(PipelineRuntime.ResolutionKey, "3D Resolution", () =>
                {
                    int index = Math.Max(Array.FindIndex(_resolutions, r => r.Equals(file.GetString(PipelineRuntime.ResolutionKey), StringComparison.OrdinalIgnoreCase)), 0);
                    if (Gui.Combo("3D Resolution", ref index, _resolutions))
                    {
                        if (index == 0)
                            file.Remove(PipelineRuntime.ResolutionKey);
                        else
                            file.Set(PipelineRuntime.ResolutionKey, _resolutions[index].ToLowerInvariant());
                    }
                    Gui.Tooltip("Automatic draws 3D at half resolution without a GPU, and at full resolution with one. The UI always stays sharp");
                }) { Tooltip = "The resolution the 3D views and the game draw at", Keywords = "resolution scale half full automatic software gpu speed" })
                .Add(new Setting(PipelineRuntime.LightShadowAtlasKey, "Light Shadow Atlas", () =>
                {
                    int size = file.GetInt(PipelineRuntime.LightShadowAtlasKey, GameSettingsFile.DefaultLightShadowAtlas);
                    int index = Math.Max(Array.FindLastIndex(_atlasSizes, s => s <= size), 0);
                    if (Gui.Combo("Light Shadow Atlas", ref index, _atlases))
                    {
                        if (_atlasSizes[index] == GameSettingsFile.DefaultLightShadowAtlas)
                            file.Remove(PipelineRuntime.LightShadowAtlasKey);
                        else
                            file.Set(PipelineRuntime.LightShadowAtlasKey, _atlasSizes[index]);
                    }
                    Gui.Tooltip("The texture all point and spot light shadows share. A smaller one gives softer shadows when many lights cast; Off turns their shadows off. The memory is only used while a light casts");
                }) { Tooltip = "The texture for the shadows of point and spot lights", Keywords = "light shadow shadows atlas point spot memory off" })
                .Add(new Setting(PipelineRuntime.ShadowResolutionKey, "Shadow Resolution", () =>
                {
                    int size = file.GetInt(PipelineRuntime.ShadowResolutionKey, GameSettingsFile.DefaultShadowResolution);
                    int index = Math.Max(Array.FindLastIndex(_shadowSizes, s => s <= size), 0);
                    if (Gui.Combo("Shadow Resolution", ref index, _resolutionNames))
                    {
                        if (_shadowSizes[index] == GameSettingsFile.DefaultShadowResolution)
                            file.Remove(PipelineRuntime.ShadowResolutionKey);
                        else
                            file.Set(PipelineRuntime.ShadowResolutionKey, _shadowSizes[index]);
                    }
                    Gui.Tooltip("The texture the sun's cascades share, one for each view. Shadow Distance and cascades are on the Directional light");
                }) { Tooltip = "The texture for the sun's shadow", Keywords = "sun directional light shadow shadows resolution cascades memory size" })
                .Add(new Setting(PipelineRuntime.SoftShadowsKey, "Soft Shadows", () =>
                {
                    int index = (int)PipelineRuntime.ParseSoftShadows(file.GetString(PipelineRuntime.SoftShadowsKey));
                    RenderQualityTier tier = PipelineRuntime.ParseTier(file.GetString(PipelineRuntime.TierKey, "high"));
                    if (Gui.Combo("Soft Shadows", ref index, SoftShadowCards.Names, option => SoftShadowCards.For(option, tier)))
                    {
                        if (index == 0)
                            file.Remove(PipelineRuntime.SoftShadowsKey);
                        else
                            file.Set(PipelineRuntime.SoftShadowsKey, ((SoftShadows)index).ToString().ToLowerInvariant());
                    }
                    Gui.Tooltip("How the shadows of lights with a size are smoothed: a Directional light's Source Angle, a Point or Spot light's Source Radius");
                }) { Tooltip = "How the shadows of lights with a size are smoothed", Keywords = "soft shadow shadows penumbra pcf pcss o-pcf filter blur sun light size taps" })
                .Add(new Setting(PipelineRuntime.AntiAliasingKey, "Anti-Aliasing", () =>
                {
                    int index = (int)PipelineRuntime.ParseAntiAliasing(file.GetString(PipelineRuntime.AntiAliasingKey));
                    RenderQualityTier tier = PipelineRuntime.ParseTier(file.GetString(PipelineRuntime.TierKey, "high"));
                    if (Gui.Combo("Anti-Aliasing", ref index, AntiAliasingCards.Names, option => AntiAliasingCards.For(option, tier)))
                    {
                        if (index == 0)
                            file.Remove(PipelineRuntime.AntiAliasingKey);
                        else
                            file.Set(PipelineRuntime.AntiAliasingKey, ((AntiAliasing)index).ToString().ToLowerInvariant());
                    }
                    Gui.Tooltip("How the edges of objects are smoothed in the Scene and Game views, render textures and the game. The UI, the grid and gizmos stay as they are");
                }) { Tooltip = "How the edges of objects are smoothed", Keywords = "anti aliasing antialiasing aa fxaa smaa taa temporal smooth edges jaggies jagged stairs" })
                .Add(Setting.Int(PipelineRuntime.BudgetKey, "Pipeline Budget",
                    () => file.GetInt(PipelineRuntime.BudgetKey, PipelineRuntime.DefaultBudget),
                    value => file.Set(PipelineRuntime.BudgetKey, value),
                    value => value < 0 ? "Can't be negative" : null,
                    "Pipeline variants the project may have before the renderer warns (0 = no budget); the Frame panel shows the count",
                    "pipeline variants budget shaders permutations"))
                .Add(Setting.Int(PipelineRuntime.DensityTargetKey, "Texture Density Target",
                    () => file.GetInt(PipelineRuntime.DensityTargetKey, PipelineRuntime.DefaultDensityTarget),
                    value => file.Set(PipelineRuntime.DensityTargetKey, value),
                    value => value < 1 ? "Has to be at least 1" : null,
                    "Texels per metre the project's textures aim for. Density Analysis in the Scene and Game views marks textures with more than twice as many",
                    "texture density texel texels per metre meter target analysis size memory"));
            return BuildProfiles.Active is { } active ? [pipelines, moods, quality, Textures(driver, active)] : [pipelines, moods, quality];
        }

        // XG_UI_TEST_SETTINGS_TEXTURES=<compression>-<downscale>: edits the Textures card once, before XG_UI_TEST_SETTINGS applies.
        private static string? _textureHook = Environment.GetEnvironmentVariable("XG_UI_TEST_SETTINGS_TEXTURES");

        private static SettingsCard Textures(Driver driver, BuildProfileStore.Entry active)
        {
            BuildProfile profile = active.Profile;
            if (_textureHook?.Split('-') is [var format, var size])
                driver.SetTextures(profile, Enum.Parse<ProfileCompression>(format, true), Enum.Parse<TextureScale>(size, true));
            _textureHook = null;
            ProfileSelection group = new(active, [active]);
            (ProfileCompression compression, TextureScale downscale) = driver.TexturesOf(profile);
            return new SettingsCard("Textures", SettingsScope.Shared, BuildProfiles.DisplayPath(profile)) { Icon = Icon.Image }
                .Add(new Setting("activeProfile", "Active build profile", () => DrawActive(active)) { Keywords = "build profile " + profile.Name })
                .Add(new Setting("textureCompression", "Compression", () =>
                {
                    if (BuildProfileSettings.CompressionRow("settings", group, 0.0f, _ => compression) is { } picked)
                        driver.SetTextures(profile, picked, downscale);
                }) { Keywords = "texture compression format bc uncompressed" })
                .Add(new Setting("textureDownscale", "Downscale", () =>
                {
                    if (BuildProfileSettings.DownscaleRow("settings", group, 0.0f, _ => downscale) is { } picked)
                        driver.SetTextures(profile, compression, picked);
                }) { Keywords = "texture size scale half quarter" })
                .Add(new Setting("textureNote", string.Empty, () =>
                {
                    ProfileGui.Note("##textures_note", "These are the active profile's values, saved in its file. Make another profile active to see and change its values.", null, 0.0f);
                    if (BuildProfiles.Current?.Entries.Where(e => e != active && driver.Textures.ContainsKey(e.Profile.Guid)).Select(e => e.Profile.Name).ToList() is { Count: > 0 } others)
                        ProfileGui.Note("##textures_others", $"Not applied yet: changes for {string.Join(", ", others)}.", KitGui.WarnColor, 0.0f);
                }));
        }

        private static void DrawActive(BuildProfileStore.Entry active)
        {
            const string open = "Open in Build Profiles";
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f), button = ToggleButton.Measure(open, null, false) + 8.0f;
            using var canvas = Gui.Canvas("##active_profile", new Vector2(width, ProfileGui.ButtonHeight + 2.0f));
            float text = KitGui.TextY(0.0f, ProfileGui.ButtonHeight);
            const string label = "Active build profile: ";
            ProfileGui.SystemIcon(canvas.Draw, active.Profile.System, new Vector2(8.0f, ProfileGui.ButtonHeight * 0.5f), 13.0f, ProfileGui.Blue);
            canvas.Draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, width - button - 6.0f, ProfileGui.ButtonHeight));
            canvas.Draw.Text(new Vector2(22.0f, text), Style.Color(StyleColor.TextDim), label);
            float x = 22.0f + Gui.MeasureText(label).x;
            using (Gui.Font(FontStyle.Bold))
                canvas.Draw.Text(new Vector2(x, text), Style.Color(StyleColor.Text), active.Profile.Name);
            canvas.Draw.PopClip();
            if (ToggleButton.Draw(canvas.Draw, "##open_profile", Rect.FromXYWH(width - button, 0.0f, button, ProfileGui.ButtonHeight), Icon.None, null, open, null, "Shows the active profile's texture settings there", false, true, ToggleDot.None).Clicked())
            {
                BuildProfilesPanel.Show(active, ProfilePage.Textures);
                ProjectSettingsDialog.Close();
            }
        }

        private static Setting PipelineSetting(SettingsFile file, AssetPicker picker, string key, string label, string tooltip) =>
            AssetSetting(file, picker, key, label, "pipeline", tooltip, "pipeline render xgp features " + label.ToLowerInvariant());

        private static Setting AssetSetting(SettingsFile file, AssetPicker picker, string key, string label, string kind, string tooltip, string keywords) => new(key, label, () =>
        {
            string guid = file.GetString(key);
            if (picker.Field(key, label, kind, ref guid))
            {
                if (guid.Length > 0)
                    file.Set(key, guid);
                else
                    file.Remove(key);
            }
            Gui.Tooltip(tooltip);
        }) { Tooltip = tooltip, Keywords = keywords };
    }
}
