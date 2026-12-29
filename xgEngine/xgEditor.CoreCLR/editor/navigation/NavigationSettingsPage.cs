// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Navigation: the agent types navmeshes are baked for and the kinds of ground (ProjectSettings/Navigation.json).
    // NavigationRuntime applies them to the engine; a player gets them from GameSettings.xgs (GameSettingsBuilder).
    [ProjectSettingsPage("Navigation", Icon = "SceneGrid", Priority = 27, Id = NavigationProjectSettings.Id, Tooltip = "The sizes navmeshes are baked for, and kinds of ground with their costs")]
    internal sealed class NavigationSettingsPage : ISettingsPage
    {
        private const float RowHeight = 24.0f;
        private const float FigureHeight = 170.0f;
        private static readonly Color32 _ground = new(90, 169, 230, 255);
        private static readonly Color32 _agent = new(127, 209, 168, 255);

        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label, SettingsPageContext context) : base(path)
            {
                Label = label;
                Context = context;
            }

            public string Label { get; }
            public SettingsPageContext Context { get; }
            public int Selected;
            public readonly Dictionary<string, (TextBuffer Buffer, string Shown)> Names = new();

            public NavigationProjectSettings Read() => NavigationProjectSettings.FromJSON(File.Draft);

            public void Write(NavigationProjectSettings settings) => settings.WriteTo(File.Draft);

            public override void Apply()
            {
                base.Apply();
                NavigationRuntime.Reload();
            }
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Shared);
            return new Driver(path, context.Relative(path), context);
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            NavigationProjectSettings settings = driver.Read();
            SettingsCard types = new("Agent Types", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.Actor,
                Description = "The sizes navmeshes are baked for. Each Nav Surface uses one.",
                DrawBody = () => DrawTypes(driver),
            };
            foreach (NavAgentTypeSettings type in settings.AgentTypes)
                types.Add(new Setting($"type.{type.Id}", type.Name, () => DrawTypes(driver)) { Keywords = "agent type radius height step slope navmesh", Validate = () => TypeProblem(settings, type) });
            SettingsCard areas = new("Areas", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.Rect,
                Description = "Kinds of ground. An agent takes the cheapest path, so a cost of 4 makes one metre count as four.",
                DrawBody = () => DrawAreas(driver),
            };
            foreach (NavAreaSettings area in settings.Areas)
                areas.Add(new Setting($"area.{area.Id}", area.Name, () => DrawAreas(driver)) { Keywords = "area cost ground colour navmesh", Validate = () => AreaProblem(settings, area) });
            return [types, areas];
        }

        private static string? TypeProblem(NavigationProjectSettings settings, NavAgentTypeSettings type) =>
            NavigationProjectSettings.NameProblem(type.Name, settings.AgentTypes.Where(t => t.Id != type.Id).Select(t => t.Name)) ?? NavigationProjectSettings.Problem(type);

        private static string? AreaProblem(NavigationProjectSettings settings, NavAreaSettings area) =>
            NavigationProjectSettings.NameProblem(area.Name, settings.Areas.Where(a => a.Id != area.Id).Select(a => a.Name)) ?? NavigationProjectSettings.Problem(area);

        private static bool NameField(Driver driver, string id, Rect rect, ref string name)
        {
            if (!driver.Names.TryGetValue(id, out var entry))
                entry = (new TextBuffer(64), "\u0001");
            if (entry.Shown != name)
            {
                entry.Buffer.Text = name;
                entry.Shown = name;
            }
            bool changed = false;
            using (var region = Gui.Region("##name_" + id, rect, out _))
                if (region.IsOpen && Gui.TextField("##name", entry.Buffer, null, rect.Width))
                {
                    name = entry.Shown = entry.Buffer.Text;
                    changed = true;
                }
            driver.Names[id] = entry;
            return changed;
        }

        private static bool Numbers(string id, Rect rect, Span<float> values, NumberFieldStyle style)
        {
            using var region = Gui.Region("##numbers_" + id, rect, out _);
            return region.IsOpen && Gui.Field("##values", values, style, 0.01f);
        }

        private static bool Trash(Painter draw, Rect rect, bool enabled, string tooltip)
        {
            bool clicked = ToggleButton.Draw(draw, "##trash", rect, Icon.Trash, null, null, null, tooltip, false, enabled, ToggleDot.None).Clicked();
            return clicked && enabled;
        }

        private static void Heading(Painter draw, float x, string text) => draw.Text(new Vector2(x, 2.0f), Style.Color(StyleColor.TextDim), text);

        private static void Problem(string? problem)
        {
            if (problem is null)
                return;
            using (Gui.Horizontal(4.0f))
            {
                using (var mark = Gui.Canvas("##problem", new Vector2(16.0f, Gui.MeasureText("A").y)))
                    mark.Draw.Icon(Icon.Warning, new Vector2(8.0f, mark.Size.y * 0.5f), 12.0f, KitGui.WarnColor);
                Gui.Label(problem);
            }
        }

        private static void DrawTypes(Driver driver)
        {
            NavigationProjectSettings settings = driver.Read();
            driver.Selected = Math.Clamp(driver.Selected, 0, settings.AgentTypes.Count - 1);
            float width = MathF.Max(Gui.AvailableSize.x, 320.0f);
            float name = MathF.Round((width - RowHeight) * 0.3f), numbers = width - name - RowHeight - 12.0f, each = numbers / 4.0f;
            using (var head = Gui.Canvas("##types_head", new Vector2(width, 20.0f)))
            {
                Heading(head.Draw, 6.0f, "Name");
                string[] titles = { "Radius", "Height", "Step", "Slope" };
                for (int i = 0; i < titles.Length; i++)
                    Heading(head.Draw, name + 6.0f + each * i + 4.0f, titles[i]);
            }
            int remove = -1;
            bool changed = false;
            for (int i = 0; i < settings.AgentTypes.Count; i++)
            {
                NavAgentTypeSettings type = settings.AgentTypes[i];
                using (Gui.Id(type.Id))
                using (var row = Gui.Canvas("##type", new Vector2(width, RowHeight)))
                {
                    if (i == driver.Selected && settings.AgentTypes.Count > 1)
                        row.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, 2.0f, RowHeight), Style.Color(StyleColor.Accent));
                    changed |= NameField(driver, "t" + type.Id, Rect.FromXYWH(6.0f, 0.0f, name - 6.0f, RowHeight), ref type.Name);
                    float[] values = { type.Radius, type.Height, type.StepHeight, type.MaxSlope };
                    if (Numbers("t", Rect.FromXYWH(name + 6.0f, 0.0f, numbers, RowHeight), values, NumberFieldStyle.Tagged("m,m,m,°")))
                    {
                        type.Radius = MathF.Max(values[0], 0.01f);
                        type.Height = MathF.Max(values[1], 0.01f);
                        type.StepHeight = MathF.Max(values[2], 0.0f);
                        type.MaxSlope = Math.Clamp(values[3], 0.0f, 89.0f);
                        changed = true;
                    }
                    if (Trash(row.Draw, Rect.FromXYWH(width - RowHeight, 1.0f, RowHeight, RowHeight - 2.0f), settings.AgentTypes.Count > 1,
                            settings.AgentTypes.Count > 1 ? $"Remove {type.Name}. Nav Surfaces that use it can't be baked" : "A project has at least one agent type"))
                        remove = i;
                }
                Rect drawn = Gui.ItemRect;
                if (Gui.MouseDown() && drawn.Contains(Gui.MousePosition))
                    driver.Selected = i;
                Problem(TypeProblem(settings, type));
            }
            if (remove >= 0)
            {
                settings.AgentTypes.RemoveAt(remove);
                changed = true;
            }
            if (changed)
                driver.Write(settings);
            driver.Selected = Math.Clamp(driver.Selected, 0, settings.AgentTypes.Count - 1);
            Figure(settings.AgentTypes[driver.Selected], width);
            using (Gui.Disabled(settings.FreeAgentTypeId() < 0))
                if (Gui.Button("Add Agent Type..."))
                    driver.Context.PromptName(new SettingsNamePrompt
                    {
                        Title = "Create Agent Type",
                        Name = string.Empty,
                        Validate = text => NavigationProjectSettings.NameProblem(text, driver.Read().AgentTypes.Select(t => t.Name)),
                        Commit = text =>
                        {
                            NavigationProjectSettings now = driver.Read();
                            now.AgentTypes.Add(new NavAgentTypeSettings { Id = now.FreeAgentTypeId(), Name = text.Trim() });
                            driver.Write(now);
                            driver.Selected = now.AgentTypes.Count - 1;
                            return null;
                        },
                    });
        }

        // The agent beside a step and a slope of its limits, to scale.
        private static void Figure(NavAgentTypeSettings type, float width)
        {
            using var canvas = Gui.Canvas("##figure", new Vector2(width, FigureHeight));
            Painter draw = canvas.Draw;
            float scale = MathF.Min(46.0f, 120.0f / MathF.Max(type.Height, 1.2f)), left = MathF.Max((width - 330.0f) * 0.5f, 0.0f);
            float middle = left + 95.0f, ground = 146.0f, radius = type.Radius * scale, height = MathF.Max(type.Height * scale, radius * 2.0f), step = type.StepHeight * scale;
            float slope = type.MaxSlope * MathF.PI / 180.0f, x1 = middle + radius + 34.0f, x2 = x1 + 44.0f;
            float run = MathF.Min(90.0f, 100.0f / MathF.Max(0.01f, MathF.Tan(slope))), rise = MathF.Tan(slope) * run;
            Span<Vector2> line = stackalloc Vector2[] { new(left + 10.0f, ground), new(x1, ground), new(x1, ground - step), new(x2, ground - step), new(x2 + run, ground - step - rise) };
            Color32 fill = new(58, 63, 71, 255);
            draw.RectFilled(Rect.FromXYWH(x1, ground - step, x2 + run - x1, step), fill);
            draw.TriangleFilled(new Vector2(x2, ground - step), new Vector2(x2 + run, ground - step), new Vector2(x2 + run, ground - step - rise), fill);
            draw.Polyline(line, _ground, false, 2.0f);
            Rect body = Rect.FromXYWH(middle - radius, ground - height, radius * 2.0f, height);
            draw.RectFilled(body, new Color32(_agent.r, _agent.g, _agent.b, 50), radius);
            draw.Rect(body, _agent, radius, 1.5f);
            Color32 dim = Style.Color(StyleColor.Text);
            draw.Line(new Vector2(middle, ground - height * 0.5f), new Vector2(middle + radius, ground - height * 0.5f), dim);
            draw.Line(new Vector2(middle - radius - 10.0f, ground), new Vector2(middle - radius - 10.0f, ground - height), dim);
            Color32 text = Style.Color(StyleColor.TextDim);
            string size = FormattableString.Invariant($"Radius {type.Radius:0.00}"), tall = FormattableString.Invariant($"{type.Height:0.00}");
            draw.Text(new Vector2(MathF.Round(middle - Gui.MeasureText(size).x * 0.5f), ground + 4.0f), text, size);
            draw.Text(new Vector2(MathF.Round(middle - radius - 14.0f - Gui.MeasureText(tall).x), MathF.Round(ground - height * 0.5f - 8.0f)), text, tall);
            draw.Text(new Vector2(MathF.Round(x1), ground + 4.0f), text, FormattableString.Invariant($"Step {type.StepHeight:0.00}"));
            draw.Text(new Vector2(MathF.Round(x2 + 44.0f), ground + 4.0f), text, FormattableString.Invariant($"Slope {type.MaxSlope:0}°"));
        }

        private static void DrawAreas(Driver driver)
        {
            NavigationProjectSettings settings = driver.Read();
            float width = MathF.Max(Gui.AvailableSize.x, 320.0f);
            float usable = width - RowHeight - 18.0f, color = MathF.Round(usable * 0.36f), name = MathF.Round(usable * 0.34f), cost = usable - color - name;
            float nameAt = 6.0f + color + 6.0f, costAt = nameAt + name + 6.0f;
            using (var head = Gui.Canvas("##areas_head", new Vector2(width, 20.0f)))
            {
                Heading(head.Draw, 6.0f, "Colour");
                Heading(head.Draw, nameAt + 4.0f, "Name");
                Heading(head.Draw, costAt + 4.0f, "Cost");
            }
            int remove = -1;
            bool changed = false;
            foreach (NavAreaSettings area in settings.Areas)
            {
                bool builtIn = area.Id < NavigationProjectSettings.BuiltInAreas;
                using (Gui.Id(100 + area.Id))
                using (var row = Gui.Canvas("##area", new Vector2(width, RowHeight)))
                {
                    NavigationProjectSettings.TryColor(area.Color, out uint rgb);
                    float[] parts = { (rgb >> 16 & 255) / 255.0f, (rgb >> 8 & 255) / 255.0f, (rgb & 255) / 255.0f };
                    if (Numbers("c", Rect.FromXYWH(6.0f, 0.0f, color, RowHeight), parts, new NumberFieldStyle { Flags = NumberFieldFlags.Color | NumberFieldFlags.Range, Min = 0.0f, Max = 1.0f, NotchTags = "r,g,b" }))
                    {
                        area.Color = $"#{Byte(parts[0]):x2}{Byte(parts[1]):x2}{Byte(parts[2]):x2}";
                        changed = true;
                    }
                    float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
                    if (builtIn)
                        row.Draw.Text(new Vector2(nameAt + 4.0f, textY), Style.Color(StyleColor.Text), area.Name);
                    else
                        changed |= NameField(driver, "a" + area.Id, Rect.FromXYWH(nameAt, 0.0f, name, RowHeight), ref area.Name);
                    float[] costs = { area.Cost };
                    if (area.Id == NavigationProjectSettings.NotWalkable)
                        row.Draw.Text(new Vector2(costAt + 4.0f, textY), Style.Color(StyleColor.TextDim), "Never entered");
                    else if (Numbers("m", Rect.FromXYWH(costAt, 0.0f, cost, RowHeight), costs, new NumberFieldStyle { Flags = NumberFieldFlags.Range, Min = 1.0f, Max = 1000.0f }))
                    {
                        area.Cost = MathF.Max(costs[0], 1.0f);
                        changed = true;
                    }
                    Rect end = Rect.FromXYWH(width - RowHeight, 1.0f, RowHeight, RowHeight - 2.0f);
                    if (builtIn)
                    {
                        row.Draw.Icon(Icon.Lock, end.Center, 12.0f, Style.Color(StyleColor.TextDim));
                        Gui.HitArea("##built_in", end);
                        Gui.Tooltip("Built in");
                    }
                    else if (Trash(row.Draw, end, true, $"Remove {area.Name}"))
                        remove = area.Id;
                }
                Problem(AreaProblem(settings, area));
            }
            if (remove >= 0)
            {
                settings.Areas.RemoveAll(a => a.Id == remove);
                changed = true;
            }
            if (changed)
                driver.Write(settings);
            using (Gui.Disabled(settings.FreeAreaId() < 0))
                if (Gui.Button("Add Area..."))
                    driver.Context.PromptName(new SettingsNamePrompt
                    {
                        Title = "Create Area",
                        Name = string.Empty,
                        Validate = text => NavigationProjectSettings.NameProblem(text, driver.Read().Areas.Select(a => a.Name)),
                        Commit = text =>
                        {
                            NavigationProjectSettings now = driver.Read();
                            now.Areas.Add(new NavAreaSettings { Id = now.FreeAreaId(), Name = text.Trim() });
                            driver.Write(now);
                            return null;
                        },
                    });
        }

        private static byte Byte(float value) => (byte)Math.Clamp(MathF.Round(value * 255.0f), 0.0f, 255.0f);
    }
}
