// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Rendering: which render pipelines (.xrp) the project runs (a default, plus optional Scene and Game ones), the quality
    // tier, the 3D resolution and the pipeline variant budget (ProjectSettings/Rendering.json). PipelineRuntime applies them.
    [ProjectSettingsPage("Rendering", Icon = "Effects", Priority = 20, Id = PipelineRuntime.SettingsId, Tooltip = "Render pipelines, the quality tier and the pipeline budget")]
    internal sealed class RenderingSettingsPage : ISettingsPage
    {
        private static readonly string[] _tiers = { "Low", "Medium", "High" };
        private static readonly string[] _resolutions = { "Automatic", "Full", "Half" };

        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label) : base(path) => Label = label;

            public string Label { get; }
            public readonly AssetPicker Default = new();
            public readonly AssetPicker Scene = new();
            public readonly AssetPicker Game = new();

            public override void Apply()
            {
                base.Apply();
                PipelineRuntime.ReloadSettings();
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
                .Add(Setting.Int(PipelineRuntime.BudgetKey, "Pipeline Budget",
                    () => file.GetInt(PipelineRuntime.BudgetKey, PipelineRuntime.DefaultBudget),
                    value => file.Set(PipelineRuntime.BudgetKey, value),
                    value => value < 0 ? "Can't be negative" : null,
                    "Pipeline variants the project may have before the renderer warns (0 = no budget); the Frame panel shows the count",
                    "pipeline variants budget shaders permutations"));
            return [pipelines, quality];
        }

        private static Setting PipelineSetting(SettingsFile file, AssetPicker picker, string key, string label, string tooltip) => new(key, label, () =>
        {
            string guid = file.GetString(key);
            if (picker.Field(key, label, "pipeline", ref guid))
            {
                if (guid.Length > 0)
                    file.Set(key, guid);
                else
                    file.Remove(key);
            }
            Gui.Tooltip(tooltip);
        }) { Tooltip = tooltip, Keywords = "pipeline render xrp features " + label.ToLowerInvariant() };
    }
}
