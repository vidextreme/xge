// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Physics: gravity, the default physics material, the fixed update clock, solver steps and the 32 collision layers
    // (ProjectSettings/Physics.json). PhysicsRuntime applies them to the engine; a standalone player gets them from
    // GameSettings.xgs (GameSettingsBuilder).
    [ProjectSettingsPage("Physics", Icon = "Physics", Priority = 25, Id = PhysicsProjectSettings.Id, Tooltip = "Gravity, the fixed update rate, solver steps and collision layers")]
    internal sealed class PhysicsSettingsPage : ISettingsPage
    {
        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label) : base(path) => Label = label;

            public string Label { get; }
            public readonly AssetPicker Material = new();
            public readonly TextBuffer[] LayerNames = Enumerable.Range(0, PhysicsProjectSettings.LayerCount).Select(_ => new TextBuffer(64)).ToArray();
            public readonly string[] Shown = new string[PhysicsProjectSettings.LayerCount];

            public PhysicsProjectSettings Read() => PhysicsProjectSettings.FromJSON(File.Draft);

            public void Write(PhysicsProjectSettings settings) => settings.WriteTo(File.Draft);

            public override void Apply()
            {
                base.Apply();
                PhysicsRuntime.Reload();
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
            SettingsCard world = new SettingsCard("World", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.Physics,
                Description = "Gravity and the physics material of colliders that have none.",
            }
                .Add(new Setting(PhysicsProjectSettings.GravityKey, "Gravity", () =>
                {
                    PhysicsProjectSettings settings = driver.Read();
                    Span<float> gravity = stackalloc float[3] { settings.Gravity[0], settings.Gravity[1], settings.Gravity[2] };
                    if (Gui.Field("Gravity", gravity, NumberFieldStyle.Tagged("x,y,z")))
                    {
                        gravity.CopyTo(settings.Gravity);
                        driver.Write(settings);
                    }
                    Gui.Tooltip("World gravity in m/s^2 (zones can override it)");
                }) { Tooltip = "World gravity in m/s^2", Keywords = "gravity world down" })
                .Add(new Setting(PhysicsProjectSettings.DefaultMaterialKey, "Default Material", () =>
                {
                    PhysicsProjectSettings settings = driver.Read();
                    string guid = settings.DefaultMaterial;
                    if (driver.Material.Field("physics.defaultMaterial", "Default Material", "physicsmaterial", ref guid))
                    {
                        settings.DefaultMaterial = guid;
                        driver.Write(settings);
                    }
                    Gui.Tooltip("Used by colliders without a physics material (none = friction 0.5, no bounce, density 1000 kg/m³)");
                }) { Tooltip = "The physics material of colliders without one", Keywords = "material friction restitution bounce xpm" });

            SettingsCard time = new SettingsCard("Time", SettingsScope.Shared, driver.Label) { Icon = Icon.Clock }
                .Add(Setting.Int(PhysicsProjectSettings.FixedUpdateHzKey, "Fixed Update Rate",
                    () => driver.Read().FixedUpdateHz,
                    value => Change(driver, s => s.FixedUpdateHz = value),
                    value => value < 1 || value > 1000 ? "Between 1 and 1000 per second" : null,
                    "Fixed steps per second: OnFixedUpdate and the simulation", "fixed update hz rate timestep", "Hz"))
                .Add(Setting.Int(PhysicsProjectSettings.MaxFixedStepsKey, "Max Fixed Steps",
                    () => driver.Read().MaxFixedSteps,
                    value => Change(driver, s => s.MaxFixedSteps = value),
                    value => value < 1 || value > 64 ? "Between 1 and 64" : null,
                    "The most fixed steps a slow frame may run; the rest of its time is dropped", "fixed steps catch up spiral", "steps"));

            SettingsCard solver = new SettingsCard("Solver", SettingsScope.Shared, driver.Label) { Icon = Icon.Settings }
                .Add(Setting.Int(PhysicsProjectSettings.VelocityStepsKey, "Velocity Steps",
                    () => driver.Read().VelocitySteps,
                    value => Change(driver, s => s.VelocitySteps = value),
                    value => value < 1 || value > 64 ? "Between 1 and 64" : null,
                    "Velocity solver iterations per step (more = stiffer stacks and joints)", "solver iterations velocity", "iter"))
                .Add(Setting.Int(PhysicsProjectSettings.PositionStepsKey, "Position Steps",
                    () => driver.Read().PositionSteps,
                    value => Change(driver, s => s.PositionSteps = value),
                    value => value < 1 || value > 64 ? "Between 1 and 64" : null,
                    "Position solver iterations per step (more = less sinking)", "solver iterations position penetration", "iter"))
                .Add(Setting.Toggle(PhysicsProjectSettings.AllowSleepKey, "Allow Sleeping",
                    () => driver.Read().AllowSleep,
                    value => Change(driver, s => s.AllowSleep = value),
                    "Bodies at rest stop simulating until something touches them", "sleep rest deactivate"));

            SettingsCard layers = new SettingsCard("Layers", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.Stack,
                Description = "Name the layers colliders use, then tick which named layers collide with each other.",
                DrawBody = () => DrawLayers(driver),
            };
            layers.Add(new Setting(PhysicsProjectSettings.LayersKey, "Layer Names", () => { }) { SearchOnly = true, Keywords = "layers collision names" });
            layers.Add(new Setting(PhysicsProjectSettings.CollisionMatrixKey, "Collision Matrix", () => { }) { SearchOnly = true, Keywords = "layers collision matrix pairs ignore" });
            return [world, time, solver, layers];
        }

        private static void Change(Driver driver, Action<PhysicsProjectSettings> change)
        {
            PhysicsProjectSettings settings = driver.Read();
            change(settings);
            driver.Write(settings);
        }

        private static void DrawLayers(Driver driver)
        {
            PhysicsProjectSettings settings = driver.Read();
            bool changed = false;
            for (int i = 0; i < PhysicsProjectSettings.LayerCount; i++)
            {
                using IdScope id = Gui.Id(i);
                if (driver.Shown[i] != settings.Layers[i])
                {
                    driver.LayerNames[i].Text = settings.Layers[i];
                    driver.Shown[i] = settings.Layers[i];
                }
                if (Gui.Field($"Layer {i}", driver.LayerNames[i]))
                {
                    settings.Layers[i] = driver.LayerNames[i].Text.Trim();
                    driver.Shown[i] = settings.Layers[i];
                    changed = true;
                }
            }

            Gui.Space(8.0f);
            Gui.Label("Collides with (named layers)");
            List<int> named = Enumerable.Range(0, PhysicsProjectSettings.LayerCount).Where(i => i == 0 || settings.Layers[i].Length > 0).ToList();
            for (int row = 0; row < named.Count; row++)
            {
                int a = named[row];
                for (int column = 0; column <= row; column++)
                {
                    int b = named[column];
                    bool on = settings.Collides(a, b);
                    if (column > 0)
                        Gui.SameLine(2.0f);
                    if (Gui.Checkbox($"##m{a}_{b}", ref on))
                    {
                        settings.SetCollides(a, b, on);
                        changed = true;
                    }
                    Gui.Tooltip($"{settings.LayerName(a)} with {settings.LayerName(b)}");
                }
                Gui.SameLine(8.0f);
                Gui.Label(settings.LayerName(a));
            }
            if (changed)
                driver.Write(settings);
        }
    }
}
