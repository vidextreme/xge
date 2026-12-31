// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Dispatch: the graph of every scene that has none of its own (ProjectSettings/Dispatch.json).
    [ProjectSettingsPage("Dispatch", Icon = "Graph", Priority = 28, Id = DispatchProjectSettings.Id, Tooltip = "The project's default Dispatch Graph")]
    internal sealed class DispatchSettingsPage : ISettingsPage
    {
        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label) : base(path) => Label = label;

            public string Label { get; }
            public readonly AssetPicker Graph = new();

            public override void Apply()
            {
                base.Apply();
                DispatchGraphs.Read();
                GameSettingsBuilder.Write();
            }
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Shared);
            return new Driver(path, context.Relative(path));
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            const string Key = DispatchProjectSettings.GraphKey;
            Driver driver = (Driver)data;
            SettingsFile file = driver.File;
            SettingsCard card = new SettingsCard("Dispatch Graph", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.Graph,
                Description = "The order the project's functions run in. A scene can choose its own graph in its Scene Settings.",
            }
                .Add(new Setting(Key, "Default Graph", () =>
                {
                    string guid = file.GetString(Key);
                    if (driver.Graph.Field(Key, "Default Graph", "dispatchgraph", ref guid))
                    {
                        if (guid.Length > 0)
                            file.Set(Key, guid);
                        else
                            file.Remove(Key);
                    }
                    Gui.Tooltip("Used by every scene without a graph of its own (none = every function runs in Default)");
                })
                {
                    Tooltip = "Used by every scene without a graph of its own",
                    Keywords = "dispatch graph default groups order parallel xgx",
                    Validate = () => Validate(file.GetString(Key)),
                });
            return [card];
        }

        private static string? Validate(string guid) =>
            guid.Length == 0 || ProjectService.Assets is null || DispatchGraphDriver.Of(guid) is not null ? null : "The Dispatch Graph is missing";
    }
}
