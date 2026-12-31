// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The panel's right side, and its test hook.
    public sealed partial class DispatchGraphPanel
    {
        private static int _hookFrame;

        private void DrawProperties()
        {
            string? node = _graph.SelectedNodes.Count == 1 ? _graph.SelectedNodes.First() : null;
            if (Selected is { } group)
                DrawGroup(group);
            else if (LinkOf(_graph.SelectedWire) is { } link)
            {
                Heading(Icon.Link, "Link", string.Empty);
                using var card = Gui.Card("##dg_link", "Link", Icon.Link, null, AccentIcon);
                Wrapped($"{link.First} finishes before {link.Then} starts.");
                if (WideButton("##cut", Icon.Trash, "Remove Link", "Remove the link (Delete)"))
                    _after = () => Unlink(link.First, link.Then);
            }
            else if (node is not null)
            {
                Heading(Icon.Lock, node switch { StartNode => "Frame Start", FixedNode => "Fixed + Physics", _ => "Render" }, "Engine stage");
                using var card = Gui.Card("##dg_stage", "Engine Stage", Icon.Lock, null, Style.Color(StyleColor.Icon));
                Wrapped(node switch
                {
                    StartNode => "Input and module updates. The Before Physics flow starts here.",
                    FixedNode => "OnFixedUpdate functions, then the physics step, as often as the fixed rate needs. Fixed functions follow the order of the groups they are in.",
                    _ => "World transforms, then the frame is drawn.",
                });
                Wrapped("It always runs at this place.");
            }
            else
            {
                using var card = Gui.Card("##dg_flow", "Flow", Icon.Graph, null, AccentIcon);
                Wrapped(_graph.SelectedNodes.Count > 1 ? $"{_graph.SelectedNodes.Count} selected." : "Select a group to see its functions and links.");
            }
        }

        private static void Heading(Icon icon, string title, string kind)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var canvas = Gui.Canvas("##side_icon", new Vector2(18.0f, 18.0f)))
                    canvas.Draw.Icon(icon, new Vector2(9.0f, 9.0f), 15.0f, AccentIcon);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(title);
                Gui.FlexibleSpace();
                if (kind.Length > 0)
                    Gui.Label(kind);
            }
            Gui.Space(2.0f);
        }

        private static bool WideButton(string id, Icon icon, string label, string tooltip)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            using var canvas = Gui.Canvas(id, new Vector2(width, ToolRow + 2.0f));
            return ToggleButton.Draw(canvas.Draw, id + "_button", Rect.FromXYWH(1.0f, 0.0f, width - 2.0f, ToolRow), icon, null, label, null, tooltip, false, true, ToggleDot.None).Clicked();
        }

        // The icon is a button that opens the icon picker, as an actor's in the Inspector.
        private void GroupHeading(DispatchProjectGroup group)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var canvas = Gui.Canvas("##group_icon", new Vector2(IconBox, IconBox)))
                {
                    Rect box = Rect.FromXYWH(0.0f, 0.0f, IconBox, IconBox);
                    Result hit = Gui.HitArea("##group_icon_hit", box);
                    if (!group.IsDefault && hit.Hovered())
                    {
                        canvas.Draw.RectFilled(box, Style.Color(StyleColor.ButtonHover), 3.0f);
                        canvas.Draw.Rect(box, Style.Color(StyleColor.Accent), 3.0f);
                    }
                    IconOf(group).Draw(canvas.Draw, box.Center, 16.0f);
                    Gui.Tooltip(group.IsDefault ? "Default keeps its icon" : "Click to change the group's icon");
                    if (!group.IsDefault && hit.Clicked())
                        PickIcon(group.Name);
                }
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(group.Name);
                Gui.FlexibleSpace();
                Gui.Label(DispatchProjectSettings.Label(group.Flow) + " group");
            }
            Gui.Space(2.0f);
        }

        private void DrawGroup(DispatchProjectGroup group)
        {
            GroupHeading(group);
            bool all = _rightTab == 0;
            if (all || _rightTab == 1)
                DrawSettings(group);
            if (all)
                Gui.Space(2.0f);
            if (all || _rightTab == 2)
                DrawFunctions(group);
            if (all)
                Gui.Space(2.0f);
            if (all || _rightTab == 3)
            {
                DrawLinks("Runs After", group.After.Select(a => (a, a, group.Name)).ToList(), group.Flow == DispatchFlow.BeforePhysics ? "Frame Start" : "Fixed + Physics");
                Gui.Space(2.0f);
                DrawLinks("Runs Before", Draft.NextOf(group.Name).Select(n => (n.Name, group.Name, n.Name)).ToList(), group.Flow == DispatchFlow.BeforePhysics ? "Fixed + Physics" : "Render");
            }
            if (all)
                Gui.Space(2.0f);
            if (all || _rightTab == 4)
                DrawCode(group);
        }

        private void DrawSettings(DispatchProjectGroup group)
        {
            using var card = Gui.Card("##dg_group", "Group", Icon.Settings, null, AccentIcon);
            if (group.IsDefault)
            {
                Gui.PropertyLabel("Enabled", "Always on");
                Gui.PropertyLabel("Parallel", "Main thread");
                Gui.Tooltip("Functions that name no group run here, one after another");
                Gui.PropertyLabel("Flow", DispatchProjectSettings.Label(group.Flow));
                return;
            }
            bool enabled = group.Enabled;
            if (Gui.Checkbox("Enabled", ref enabled))
                Edit(() => group.Enabled = enabled);
            Gui.Tooltip("Off: the group's functions don't run, and calls to them are dropped");
            bool parallel = group.Parallel;
            if (Gui.Checkbox("Parallel", ref parallel))
                Edit(() => group.Parallel = parallel);
            Gui.Tooltip("Its functions may run on worker threads, many instances at once. They may change only their own component; most engine calls throw there.");
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using var flows = Gui.Canvas("##dg_flows", new Vector2(width, ToolRow + 2.0f));
            for (int i = 0; i < _flows.Length; i++)
            {
                DispatchFlow flow = _flows[i];
                if (ToggleButton.Draw(flows.Draw, "##flow" + i, Rect.FromXYWH(1.0f + i * width * 0.5f, 0.0f, width * 0.5f - 2.0f, ToolRow), Icon.None, null, DispatchProjectSettings.Label(flow), null,
                    (flow == DispatchFlow.BeforePhysics ? "Before the fixed steps and physics" : "After physics, before rendering") + (group.Flow == flow ? string.Empty : ". Its links are removed"),
                    group.Flow == flow, true, ToggleDot.Radio).Clicked() && group.Flow != flow)
                    _after = () => SetFlow(group.Name, flow);
            }
        }

        private void DrawFunctions(DispatchProjectGroup group)
        {
            using var card = Gui.Card("##dg_functions", "Functions", Icon.Script, null, AccentIcon);
            List<DispatchFunction> functions = FunctionsOf(group.Name).ToList();
            if (functions.Count == 0)
            {
                Wrapped(group.IsDefault ? "Functions that name no group run here." : "Name this group in code to put a function in it.");
                return;
            }
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            for (int i = 0; i < functions.Count; i++)
            {
                DispatchFunction function = functions[i];
                using var row = Gui.Canvas("##fn" + i, new Vector2(width, RowHeight));
                bool hovered = row.Interaction.Hovered();
                if (hovered)
                    row.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.ButtonHover), 2.0f);
                float right = width - 4.0f;
                if (Timed && function.Kind is not null)
                {
                    string time = function.Live ? function.Ms.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "-";
                    row.Draw.Text(new Vector2(right - Gui.MeasureText(time).x, TextY()), Style.Color(StyleColor.TextDim), time);
                    right -= 38.0f;
                }
                string place = PlaceOf(function, group.Parallel);
                right -= Gui.MeasureText(place).x;
                row.Draw.Text(new Vector2(right, TextY()), place == "Workers" ? ParallelColor : Style.Color(StyleColor.TextDim), place);
                row.Draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, MathF.Max(right - 6.0f, 10.0f), RowHeight));
                row.Draw.Text(new Vector2(4.0f, TextY()), Style.Color(StyleColor.Text), function.Name);
                row.Draw.PopClip();
                if (hovered)
                    Gui.Tooltip(function.Name + (function.Live ? $"\n{function.Count} last frame" : function.Kind is null ? "\nRuns when code calls it with Dispatch.Call" : "\nNo instance yet")
                        + (function.Wanted != function.Group ? $"\nNames {function.Wanted}, which this graph doesn't have" : string.Empty));
            }
        }

        private void DrawLinks(string title, List<(string Shown, string First, string Then)> links, string otherwise)
        {
            using var card = Gui.Card("##dg_" + title, title, Icon.Graph, null, AccentIcon);
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            if (links.Count == 0)
            {
                using var none = Gui.Canvas("##none", new Vector2(width, RowHeight));
                none.Draw.Text(new Vector2(4.0f, TextY()), Style.Color(StyleColor.TextDim), otherwise);
                return;
            }
            foreach ((string shown, string first, string then) in links)
            {
                using var row = Gui.Canvas("##link_" + shown, new Vector2(width, RowHeight));
                if (ToggleButton.Draw(row.Draw, "##go", Rect.FromXYWH(1.0f, 0.0f, width - 26.0f, RowHeight - 1.0f), Icon.Script, null, shown, null, $"Select {shown}", false, true, ToggleDot.None).Clicked())
                    _after = () => Pick(shown);
                if (ToggleButton.Draw(row.Draw, "##cut", Rect.FromXYWH(width - 23.0f, 0.0f, 22.0f, RowHeight - 1.0f), Icon.WinClose, null, null, null, "Remove the link", false, true, ToggleDot.None).Clicked())
                    _after = () => Unlink(first, then);
            }
        }

        private void DrawCode(DispatchProjectGroup group)
        {
            using var card = Gui.Card("##dg_code", "Use in Code", Icon.Code, null, AccentIcon);
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using (var languages = Gui.Canvas("##dg_languages", new Vector2(width, ToolRow + 4.0f)))
            {
                if (ToggleButton.Draw(languages.Draw, "##cs", Rect.FromXYWH(1.0f, 0.0f, width * 0.5f - 2.0f, ToolRow), Icon.None, null, "C#", null, "In a component of the project's scripts", !_cpp, true, ToggleDot.Radio).Clicked())
                    _cpp = false;
                if (ToggleButton.Draw(languages.Draw, "##cpp", Rect.FromXYWH(width * 0.5f + 1.0f, 0.0f, width * 0.5f - 2.0f, ToolRow), Icon.None, null, "C++", null, "In a native module", _cpp, true, ToggleDot.Radio).Clicked())
                    _cpp = true;
            }
            using (Gui.Font(FontStyle.Mono))
                Wrapped(_cpp
                    ? $"xg::DispatchStepDesc step = {{}};\nstep.Name = \"Wind.Gust\";\nstep.Group = \"{group.Name}\";\nstep.Function = &Gust;\ngraph->AddStep(moduleId, &step);"
                    : $"[Tick]\n[DispatchGroup(\"{group.Name}\")]\nprivate void Think(float dt)", true);
        }

        // ------------------------------------------------------------
        // Hook: XG_UI_TEST_DISPATCH=<step>,... (one step every 20 frames from frame 90): select:<group>, add:<group>,
        // addafter:<group>=<new>, rename:<group>=<new>, remove:<group>, link:<first>=<then>, unlink:<first>=<then>,
        // parallel:<group>, enabled:<group>, flow:<group>, wire:<first>=<then>, stage:<start|fixed|render>, arrange, dialog,
        // new:<name>, open:<path>, openscene|addscene:<path>, inspectscene, scenegraph:<path>, picker, ask:<group> (Remove), tab:<n>, timings, follow, preview, play, next, back, races, cpp, fit, undo, redo, save, revert, wait. Logs [DispatchGraph].
        // ------------------------------------------------------------
        public static void UpdateHook()
        {
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_DISPATCH") is not { Length: > 0 } hook)
                return;
            _hookFrame++;
            string[] steps = hook.Split(',', StringSplitOptions.RemoveEmptyEntries);
            int step = (_hookFrame - 90) / 20;
            if (_hookFrame == 60)
                Open();
            if (_hookFrame < 90 || (_hookFrame - 90) % 20 != 0 || step >= steps.Length || ImUI.RegisteredPanels.OfType<DispatchGraphPanel>().FirstOrDefault() is not { } panel)
                return;
            panel.RunStep(steps[step]);
            string groups = string.Join(" ", panel.Draft.InOrder().Select(g => $"{g.Name}{(g.Parallel ? "*" : string.Empty)}{(g.Enabled ? string.Empty : "!")}{(g.After.Count > 0 ? "<" + string.Join("+", g.After) : string.Empty)}{(g.Flow == DispatchFlow.AfterPhysics ? "@after" : string.Empty)}"));
            string engine = string.Join(" ", DispatchGraph.GetGroups().Select(g => $"{g.Name}:{g.StepCount}"));
            Debug.Log($"[DispatchGraph] Hook {steps[step]}: {groups}; engine {engine}; graph {panel._driver?.Path} in use {panel.InUse} by {DispatchGraphs.InUseBy}, engine '{DispatchGraph.InUse.Name}', used by {string.Join("+", UsersOf(panel._shown))}; unsaved {panel._driver?.HasPendingChanges}; selected {panel.Selected?.Name}; {panel._functions.Count} functions; undo \"{(SceneUndo.System is { CanUndo: true } history ? history.Entries[history.Cursor - 1].Label : string.Empty)}\"; following {panel._follow}, asking {ConfirmDialog.Current is not null}; preview {string.Join(" ", panel._steps.Select(x => $"{x.Name}@{x.Start}{(x.Row > 0 ? "w" + x.Row : string.Empty)}"))}, at {panel._playhead:0.00}, running {string.Join("+", panel._graph.Nodes.Where(n => n.State == GraphNodeState.Running).Select(n => n.Title))}, {panel._graph.Wires.Count(w => w.Lit)} links lit; {panel._raceChecked} checked, {panel._races.Count} races");
        }

        private void RunStep(string step)
        {
            int colon = step.IndexOf(':');
            string verb = colon < 0 ? step : step[..colon];
            string arg = colon < 0 ? string.Empty : step[(colon + 1)..];
            string[] pair = arg.Split('=');
            string value = pair.Length > 1 ? pair[1] : string.Empty;
            switch (verb)
            {
                case "select": Pick(arg); break;
                case "add": Create(arg, DispatchFlow.BeforePhysics, null, null, null); break;
                case "addafter" when Draft.Find(pair[0]) is { } first: Create(value, first.Flow, first.Name, null, new Vector2(first.X, first.Y + DispatchProjectSettings.RowStep)); break;
                case "rename": Rename(pair[0], value); break;
                case "remove": Remove(arg); break;
                case "ask": ConfirmRemove(arg); break;
                case "link" when !Blocked(): Try(Draft.Link(pair[0], value)); break;
                case "unlink": Unlink(pair[0], value); break;
                case "parallel" when Draft.Find(arg) is { } group: Edit(() => group.Parallel = !group.Parallel); break;
                case "enabled" when Draft.Find(arg) is { } group: Edit(() => group.Enabled = !group.Enabled); break;
                case "flow" when Draft.Find(arg) is { } group: SetFlow(arg, group.Flow == DispatchFlow.BeforePhysics ? DispatchFlow.AfterPhysics : DispatchFlow.BeforePhysics); break;
                case "icon": SetIcon(pair[0], value.Length > 0 ? new EditorIcon(value.Split('@')[0], value.Contains('@') ? "#" + value.Split('@')[1] : null) : null); break;
                case "pickicon": PickIcon(arg, new Vector2(500.0f, 120.0f)); break;
                case "wire": _graph.Select(Array.Empty<string>(), LinkPrefix + pair[0] + LinkSeparator + value); break;
                case "stage": _graph.Select(new[] { arg }); break;
                case "arrange": Arrange(); break;
                case "dialog": PromptCreate(DispatchFlow.BeforePhysics); break;
                case "tab" when int.TryParse(arg, out int tab): _rightTab = tab; break;
                case "timings": _timings = !_timings; break;
                case "follow": ToggleFollow(); break;
                case "preview": _previewOpen = !_previewOpen; break;
                case "play": TogglePlay(); break;
                case "next": NextStep(); break;
                case "back": StopPreview(); break;
                case "races": DispatchGraph.RaceCheck = !DispatchGraph.RaceCheck; break;
                case "cpp": _cpp = !_cpp; break;
                case "fit": _graph.Frame(false); break;
                case "undo": SceneUndo.System?.Undo(); break;
                case "redo": SceneUndo.System?.Redo(); break;
                case "save": Save(); break;
                case "revert": _driver?.Revert(); break;
                case "new" when AssetTemplates.CreateDispatchGraph(NewFolder(), arg + DispatchGraphAsset.Extension) is { } made: AssetUndo.Created(made); OpenGraph(made); break;
                case "open": OpenGraph(arg); break;
                case "openscene": SceneManager.Open(arg); break;
                case "addscene": SceneManager.LoadAdditive(arg); break;
                case "inspectscene" when SceneManager.Active is { } shown: Selection.Set(SceneManager.RefOf(shown)); break;
                case "scenegraph" when SceneManager.Active is { } scene: SceneManager.EditSettings(scene, x => x.DispatchGraph = ProjectService.Assets?.GuidOf(arg) ?? string.Empty); break;
                case "picker": _pickerTest = true; break;
                case "wait": break;
                default: Debug.LogWarning($"[DispatchGraph] Hook {step}: unknown step"); break;
            }
        }
    }
}
