// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // One row per trait or layer: its number, the icon button and the name. Both pages work the same.
    internal abstract class NodeLabelPage : ISettingsPage
    {
        private const float RowHeight = 22.0f;
        private const float RowGap = 2.0f;
        private const float LabelWidth = 76.0f;

        private static readonly Color32 _untinted = new(200, 200, 200, 255);
        private static readonly Color32 _dimmed = new(160, 160, 160, 255);

        internal sealed class Driver : SettingsFileDriver, IUndoDraft
        {
            private readonly Func<JsonObject, NodeLabelSettings> _read;
            private readonly string _kind;

            public Driver(string path, string label, string kind, Func<JsonObject, NodeLabelSettings> read) : base(path)
            {
                _kind = kind;
                Label = label;
                _read = read;
            }

            public string Label { get; }
            public readonly IconField Icons = new("##node_label_icons", IconTint.Always);
            public readonly TextBuffer[] Names = Enumerable.Range(0, NodeLabelSettings.Count).Select(_ => new TextBuffer(NodeLabelSettings.MaxNameLength + 1)).ToArray();
            public readonly string?[] Shown = new string?[NodeLabelSettings.Count];

            public NodeLabelSettings Read() => _read(File.Draft);

            public void Change(int index, Action<NodeLabel> change)
            {
                NodeLabelSettings settings = Read();
                change(settings.Labels[index]);
                settings.WriteTo(File.Draft);
            }

            public string? DescribeUndo(string before, string after)
            {
                NodeLabel[] was = _read((JsonObject)JsonNode.Parse(before)!).Labels, now = _read((JsonObject)JsonNode.Parse(after)!).Labels;
                int[] changed = Enumerable.Range(0, was.Length).Where(i => was[i].Name != now[i].Name || was[i].EditorIcon != now[i].EditorIcon).ToArray();
                if (changed.Length != 1)
                    return null;
                int index = changed[0];
                bool renamed = was[index].Name != now[index].Name, redrawn = was[index].EditorIcon != now[index].EditorIcon;
                return renamed && redrawn ? $"Edit {_kind} {index}" : renamed ? $"Set Name of {_kind} {index}" : $"Set Icon of {_kind} {index}";
            }

            public override void Apply()
            {
                base.Apply();
                NodeLabelRuntime.Reload();
            }
        }

        public abstract ISettingsDriver CreateDriver(SettingsPageContext context);

        public abstract IReadOnlyList<SettingsCard> Describe(ISettingsDriver driver);

        // What one is called on the page ("Trait"), and the icon of one without its own (None = a dot).
        protected abstract string Kind { get; }
        protected abstract Icon DefaultIcon { get; }

        protected SettingsCard List(Driver driver, string title, Icon icon, string description, string keywords)
        {
            SettingsCard card = new(title, SettingsScope.Shared, driver.Label) { Icon = icon, Description = description };
            NodeLabelSettings settings = driver.Read();
            for (int i = settings.First; i < NodeLabelSettings.Count; i++)
            {
                int index = i;
                card.Add(new Setting($"{settings.Key}.{i}", settings.Labels[i].IsNamed ? $"{Kind} {i}: {settings.Labels[i].Name}" : $"{Kind} {i}", () => Row(driver, index)) { Keywords = keywords });
            }
            return card;
        }

        // Test hook (XG_UI_TEST_ICON_PICKER=traits|layers[:search=<text>][:pick=<name>]): opens the picker of the first one
        // a project can name; needs the page open (XG_UI_TEST_SETTINGS).
        private static IconPicker.HookSpec? _hook = IconPicker.ParseHook();
        private static int _hookFrames;

        private void RunHook(Driver driver, int index, string id, Vector2 position)
        {
            int first = Math.Max(driver.Read().First, 1);
            if (_hook is not { } hook || index != first || hook.Target != driver.Read().Key || ++_hookFrames < 30)
                return;
            _hook = null;
            if (driver.Read().Labels[index].IsNamed is false)
                driver.Change(index, l => l.Name = "Hook");
            driver.Icons.Hook(hook.Search, hook.Pick);
            driver.Icons.Open(id, driver.Read().Labels[index].EditorIcon, DefaultIcon, picked => driver.Change(index, l => l.EditorIcon = picked), position);
        }

        private void Row(Driver driver, int index)
        {
            NodeLabel label = driver.Read().Labels[index];
            string id = "##icon" + index;
            float width = MathF.Max(Gui.AvailableSize.x, 240.0f);
            using (var row = Gui.Canvas("##row", new Vector2(width, RowHeight + RowGap)))
            {
                row.Draw.Text(new Vector2(0.0f, MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f)), Style.Color(StyleColor.Text), $"{Kind} {index}");
                using (var icon = Gui.Region("##icon", Rect.FromXYWH(LabelWidth, 1.0f, IconField.ButtonWidth, IconField.ButtonHeight), out _))
                    if (icon.IsOpen)
                        driver.Icons.Button(id, label.EditorIcon, DefaultIcon, picked => driver.Change(index, l => l.EditorIcon = picked),
                            label.IsNamed ? $"The {Kind.ToLowerInvariant()}'s icon and colour" : $"Name the {Kind.ToLowerInvariant()} first", label.IsNamed,
                            index == 0 ? _dimmed : _untinted);
                float left = LabelWidth + IconField.ButtonWidth + 6.0f;
                Rect field = Rect.FromXYWH(left, 0.0f, width - left, RowHeight);
                if (driver.Shown[index] != label.Name)
                    driver.Names[index].Text = driver.Shown[index] = label.Name;
                using (var name = Gui.Region("##name", field, out _))
                    if (name.IsOpen && Gui.TextField("##text", driver.Names[index], index == 0 ? "Default" : "Not used", field.Width))
                    {
                        string text = driver.Names[index].Text.Trim();
                        driver.Shown[index] = text;
                        driver.Change(index, l => l.Name = text);
                    }
            }
            RunHook(driver, index, id, Gui.ItemRect.min + new Vector2(-IconField.ButtonWidth - 6.0f, RowHeight + RowGap));
            driver.Icons.OnGUI(id);
        }
    }

    // Traits: what the project calls its own traits (ProjectSettings/Traits.json).
    [ProjectSettingsPage("Traits", Icon = "Tag", Priority = 11, Id = TraitProjectSettings.Id, Tooltip = "The project's own actor traits: names, icons and colours")]
    internal sealed class TraitSettingsPage : NodeLabelPage
    {
        protected override string Kind => "Trait";
        protected override Icon DefaultIcon => Icon.None;

        public override ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Shared);
            return new Driver(path, context.Relative(path), Kind, TraitProjectSettings.FromJSON);
        }

        public override IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            SettingsCard engine = new SettingsCard("Engine Traits", SettingsScope.Shared)
            {
                Icon = Icon.Settings,
                Description = "The engine keeps the first 8. They can't be renamed.",
            }
                .Add(Setting.ReadOnly("traits.navmesh", "Include in Navmesh", () => "Navmesh bakes read the actor's colliders",
                    "An actor without it is left out of every navmesh bake", "engine trait navmesh navigation bake ignore"));
            return [engine, List(driver, "Project Traits", Icon.Tag, "An actor can have any number of these. Scripts read them with Actor.HasTrait.", "trait name icon colour tint actor flag")];
        }
    }

    // Layers: the 32 layers' names (ProjectSettings/Layers.json). Which ones collide is on the Physics page.
    [ProjectSettingsPage("Layers", Icon = "Stack", Priority = 12, Id = LayerProjectSettings.Id, Tooltip = "The layers actors are on: names, icons and colours")]
    internal sealed class LayerSettingsPage : NodeLabelPage
    {
        protected override string Kind => "Layer";
        protected override Icon DefaultIcon => Icon.Stack;

        public override ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Shared);
            JsonObject? physics = LayerProjectSettings.ReadPhysics(context.ProjectRoot);
            return new Driver(path, context.Relative(path), Kind, root => LayerProjectSettings.FromJSON(root, physics));
        }

        public override IReadOnlyList<SettingsCard> Describe(ISettingsDriver data) =>
            [List((Driver)data, "Layers", Icon.Stack, "Each actor is on one layer. Physics says which layers collide.", "layer name icon colour tint actor")];
    }
}
