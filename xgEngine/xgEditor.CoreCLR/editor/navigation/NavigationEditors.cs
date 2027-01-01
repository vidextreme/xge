// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    internal static class NavigationFields
    {
        public static readonly Color32 Good = KitGui.OkColor;
        public static readonly Color32 Warn = KitGui.WarnColor;
        public static readonly Color32 Bad = KitGui.ErrorColor;

        public static bool Radio(string label, ref int value, string[] choices, string? tooltip = null)
        {
            if (!UIFields.Radio(label.Replace(" ", string.Empty), label, value, choices, tooltip, out int picked))
                return false;
            value = picked;
            return true;
        }

        public static bool Number(string label, ref float value, string tag, string? tooltip = null, float max = 100000.0f, float speed = 0.05f)
        {
            Span<float> one = stackalloc float[1] { value };
            bool changed = Gui.Field(label, one, new NumberFieldStyle { NotchTags = tag }, speed);
            if (tooltip is not null)
                Gui.Tooltip(tooltip);
            if (changed)
                value = Math.Clamp(one[0], 0.0f, max);
            return changed;
        }

        public static bool Point(string label, ref Vector3 value, string? tooltip = null, bool positive = false)
        {
            Span<float> v = stackalloc float[3] { value.x, value.y, value.z };
            bool changed = Gui.Field(label, v, NumberFieldStyle.Tagged("x,y,z"), 0.05f);
            if (tooltip is not null)
                Gui.Tooltip(tooltip);
            if (changed)
                value = positive ? new Vector3(MathF.Abs(v[0]), MathF.Abs(v[1]), MathF.Abs(v[2])) : new Vector3(v[0], v[1], v[2]);
            return changed;
        }

        public static void AgentType(ref uint id, string tooltip)
        {
            List<NavAgentTypeSettings> types = NavigationProjectSettings.Active.AgentTypes;
            uint now = id;
            int index = types.FindIndex(t => t.Id == now);
            List<string> names = types.Select(t => t.Name).ToList();
            if (index < 0)
            {
                index = names.Count;
                names.Add($"Missing ({id})");
            }
            if (Gui.Combo("Agent Type", ref index, names) && index < types.Count)
                id = (uint)types[index].Id;
            Gui.Tooltip(tooltip);
        }

        public static void Area(ref uint id, bool allowNotWalkable, string? tooltip)
        {
            List<NavAreaSettings> areas = NavigationProjectSettings.Active.Areas.Where(a => allowNotWalkable || a.Id != NavigationProjectSettings.NotWalkable).ToList();
            uint now = id;
            int index = areas.FindIndex(a => a.Id == now);
            List<string> names = areas.Select(a => a.Name).ToList();
            if (index < 0)
            {
                index = names.Count;
                names.Add($"Missing ({id})");
            }
            if (Gui.Combo("Area", ref index, names) && index < areas.Count)
                id = (uint)areas[index].Id;
            if (tooltip is not null)
                Gui.Tooltip(tooltip);
        }

        public static void Note(string text, bool warn = false)
        {
            if (!warn)
            {
                KitGui.WrappedLabel(text);
                return;
            }
            using (Gui.Horizontal(4.0f))
            {
                using (var mark = Gui.Canvas("##warn", new Vector2(16.0f, Gui.MeasureText("A").y)))
                    mark.Draw.Icon(Icon.Warning, new Vector2(8.0f, mark.Size.y * 0.5f), 12.0f, Warn);
                using (Gui.Vertical())
                    KitGui.WrappedLabel(text);
            }
        }

        public static object Back<T>(object data, T value) where T : struct => data is T ? value : TypeBridge.Convert(value, data.GetType()) ?? data;

        public static T Read<T>(object data, T fallback) where T : struct => data is T own ? own : (T)(TypeBridge.Convert(data, typeof(T)) ?? fallback);
    }

    public sealed class NavSurfaceEditor : IComponentDataEditor
    {
        private static readonly string[] _planes = { "XZ (3D)", "XY (2D)" };
        private static readonly string[] _bounds = { "All Colliders", "Box" };
        private static readonly string[] _cells = { "Auto", "Custom" };
        private readonly LayerMaskField _layers = new();
        private readonly TraitMaskField _traits = new();

        public string DataType => typeof(NavSurfaceData).FullName!;

        public object OnGUI(ActorID actor, object data)
        {
            NavSurfaceData surface = NavigationFields.Read(data, NavSurfaceData.Default);
            int plane = (int)surface.Plane, bounds = (int)surface.Bounds, custom = surface.CellSize > 0.0f ? 1 : 0;
            if (NavigationFields.Radio("Plane", ref plane, _planes, "The plane agents walk on"))
                surface.Plane = (NavigationPlane)plane;
            NavigationFields.AgentType(ref surface.AgentType, "The size this navmesh is made for");
            if (NavigationFields.Radio("Bounds", ref bounds, _bounds, "What the navmesh covers"))
                surface.Bounds = (NavSurfaceBounds)bounds;
            Vector3 size = surface.Size;
            if (surface.Bounds == NavSurfaceBounds.Box && NavigationFields.Point("Size", ref size, "The box's full extent on each axis, in metres", true))
                surface.Size = size;
            uint layers = ~surface.IgnoredLayers;
            if (_layers.Draw("layers", "Layers", ref layers, "Collision layers that are read"))
                surface.IgnoredLayers = ~layers;
            NodeTraits traits = surface.IgnoredTraits;
            if (_traits.Draw("traits", "Ignored Traits", ref traits, "Actors with any of these project traits are left out of this surface's bake"))
                surface.IgnoredTraits = traits;
            float standard = (NavigationProjectSettings.Active.AgentType(surface.AgentType)?.Radius ?? 0.4f) / 3.0f;
            if (NavigationFields.Radio("Cell Size", ref custom, _cells, "Smaller cells follow walls more closely and take longer to bake"))
                surface.CellSize = custom == 0 ? 0.0f : MathF.Round(standard, 3);
            if (surface.CellSize > 0.0f)
            {
                float cell = surface.CellSize;
                if (NavigationFields.Number(" ", ref cell, "m", null, 10.0f, 0.005f))
                    surface.CellSize = MathF.Max(cell, 0.01f);
            }
            return NavigationFields.Back(data, surface);
        }
    }

    public sealed class NavSurfacePreview : IComponentPreview, ICardBadges
    {
        private readonly AssetPicker _asset = new();

        public string ComponentType => typeof(NavSurface).FullName!;
        public string Title => "Navmesh";
        public Icon Icon => Icon.SceneGrid;

        public void AddBadges(ActorID actor)
        {
            (string text, Color32 color) = State(actor) switch
            {
                "Unavailable" => ("Unavailable", NavigationFields.Bad),
                "Baking" => ("Baking", Style.Color(StyleColor.Accent)),
                "Baked" => ("Baked", NavigationFields.Good),
                { } other => (other, NavigationFields.Warn),
            };
            Gui.CardBadge(text, color);
        }

        private static string State(ActorID actor) =>
            !Navigation.IsAvailable ? "Unavailable" : NavigationBaker.IsBaking(actor) ? "Baking"
            : Navigation.GetInfo(Navigation.SurfaceNavmesh(actor)).TileCount == 0 ? "Not Baked"
            : NavigationBaker.OutOfDate(actor) is not null ? "Out of Date" : "Baked";

        public void OnGUI(ActorID actor, object component)
        {
            if (!ComponentData.TryGet(actor, out NavSurfaceData data))
                return;
            if (!Navigation.IsAvailable)
                NavigationFields.Note(NavigationRuntime.Missing, true);
            string guid = data.Navmesh.ToString();
            if (_asset.Field("navmesh", "Asset", NavmeshAssets.ItemKind, ref guid))
            {
                ComponentData.Get<NavSurfaceData>(actor).Navmesh = AssetReference.FromText(guid);
                SceneManager.Touch(SceneManager.SceneOfTree(actor));
            }
            NavmeshInfo info = Navigation.GetInfo(Navigation.SurfaceNavmesh(actor));
            bool baking = NavigationBaker.IsBaking(actor);
            if (baking)
                Progress(info);
            else if (info.TileCount > 0)
            {
                Gui.PropertyLabel("Tiles", info.TileCount.ToString());
                Gui.PropertyLabel("Polygons", info.PolygonCount.ToString());
                if (NavigationBaker.OutOfDate(actor) is { } why)
                    NavigationFields.Note($"{why} Bake again to update it.", true);
                if (SceneManager.SceneOfTree(actor) is { Path: null })
                    NavigationFields.Note("Save the scene to keep its navmesh.", true);
            }
            Gui.Space(4.0f);
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f), half = MathF.Floor((width - 4.0f) * 0.5f);
            using var row = Gui.Canvas("##buttons", new Vector2(width, 24.0f));
            string? blocked = NavigationBaker.Blocked;
            bool canBake = blocked is null && !baking, canClear = blocked is null && !baking && (info.TileCount > 0 || !data.Navmesh.IsNone);
            if (ToggleButton.Draw(row.Draw, "##bake", Rect.FromXYWH(0.0f, 1.0f, half, 22.0f), Icon.None, null, "Bake", null,
                    blocked ?? "Makes the navmesh from the colliders that don't move", false, canBake, ToggleDot.None).Clicked() && canBake)
                NavigationBaker.Start(actor);
            if (ToggleButton.Draw(row.Draw, "##clear", Rect.FromXYWH(half + 4.0f, 1.0f, width - half - 4.0f, 22.0f), Icon.None, null, "Clear", null,
                    blocked ?? "Takes the navmesh off this surface. Its file stays", false, canClear, ToggleDot.None).Clicked() && canClear)
                NavigationBaker.Clear(actor);
        }

        private static void Progress(in NavmeshInfo info)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 40.0f), part = info.TilesTotal > 0 ? Math.Clamp(info.TilesDone / (float)info.TilesTotal, 0.0f, 1.0f) : 0.0f;
            using var bar = Gui.Canvas("##progress", new Vector2(width, 8.0f));
            bar.Draw.RectFilled(Rect.FromXYWH(0.0f, 1.0f, width, 6.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            bar.Draw.RectFilled(Rect.FromXYWH(0.0f, 1.0f, MathF.Max(width * part, 6.0f), 6.0f), Style.Color(StyleColor.Accent), 3.0f);
        }
    }

    public sealed class NavAgentEditor : IComponentDataEditor
    {
        private const float ChoiceWidth = 90.0f;

        public string DataType => typeof(NavAgentData).FullName!;

        public object OnGUI(ActorID actor, object data)
        {
            NavAgentData agent = NavigationFields.Read(data, NavAgentData.Default);
            NavigationFields.AgentType(ref agent.AgentType, "The navmesh it walks on");
            NavigationFields.Number("Speed", ref agent.Speed, "m/s");
            NavigationFields.Number("Acceleration", ref agent.Acceleration, "m/s²", null, 10000.0f, 0.1f);
            NavigationFields.Number("Turn Speed", ref agent.TurnSpeed, "°/s", "0 = it doesn't turn", 100000.0f, 1.0f);
            NavigationFields.Number("Stopping Distance", ref agent.StoppingDistance, "m", "How close counts as arrived", 1000.0f, 0.01f);
            bool avoidance = (agent.Flags & NavAgentFlags.Avoidance) != 0;
            if (Gui.Checkbox("Avoidance", ref avoidance))
                agent.Flags = avoidance ? agent.Flags | NavAgentFlags.Avoidance : agent.Flags & ~NavAgentFlags.Avoidance;
            Gui.Tooltip("Steers around other agents");
            if (avoidance)
            {
                if (Gui.Field("Priority", ref agent.Priority))
                    agent.Priority = Math.Clamp(agent.Priority, 0, 100);
                Gui.Tooltip("Agents with a lower priority give way. 0 to 100");
            }
            Areas(ref agent.IgnoredAreas);
            return NavigationFields.Back(data, agent);
        }

        private static void Areas(ref uint ignored)
        {
            List<NavAreaSettings> areas = NavigationProjectSettings.Active.Areas.Where(a => a.Id != NavigationProjectSettings.NotWalkable).ToList();
            float width = MathF.Max(Gui.AvailableSize.x, 140.0f), left = KitGui.LabelWidth(width);
            int columns = Math.Max((int)((width - left + 2.0f) / (ChoiceWidth + 2.0f)), 1), rows = (areas.Count + columns - 1) / columns;
            float each = MathF.Floor((width - left - 2.0f * (columns - 1)) / columns);
            using var canvas = Gui.Canvas("##areas", new Vector2(width, rows * 24.0f - 2.0f));
            canvas.Draw.Text(new Vector2(0.0f, MathF.Round(11.0f - Gui.MeasureText("A").y * 0.5f)), Style.Color(StyleColor.Text), "Allowed Areas");
            for (int i = 0; i < areas.Count; i++)
            {
                uint bit = 1u << areas[i].Id;
                bool on = (ignored & bit) == 0;
                Rect rect = Rect.FromXYWH(left + i % columns * (each + 2.0f), i / columns * 24.0f, each, 22.0f);
                if (ToggleButton.Draw(canvas.Draw, "##area" + areas[i].Id, rect, Icon.None, null, ChoreoGraphView.Fit(areas[i].Name, each - 14.0f), null, areas[i].Name, on, true, ToggleDot.Check).Clicked())
                    ignored ^= bit;
            }
        }
    }

    // The way the selected Nav Agent would take to a target that is dragged in the Scene view. Not saved.
    internal static class NavPathTest
    {
        private static readonly Dictionary<ulong, Vector3> _targets = new();
        private static readonly NavPath _path = new();

        public static NavPath Path => _path;

        public static Vector3 TargetOf(ActorID actor)
        {
            if (_targets.TryGetValue(actor.Value, out Vector3 target))
                return target;
            Vector3 at = Transform.Of(actor).Position;
            return new Vector3(at.x + 3.0f, at.y, at.z);
        }

        public static void SetTarget(ActorID actor, Vector3 target) => _targets[actor.Value] = target;

        // The one selected Nav Agent outside play.
        public static bool TryGetAgent(out ActorID actor, out NavAgentData data)
        {
            data = default;
            actor = Selection.Count == 1 ? Selection.ActiveActor : ActorID.InvalidID;
            return actor != ActorID.InvalidID && !PlayMode.IsActive && Transform.Exists(actor) && ComponentData.TryGet(actor, out data);
        }

        public static void Find(ActorID actor, in NavAgentData data) =>
            Navigation.FindPath(Transform.Of(actor).Position, TargetOf(actor), _path, data.AgentType, ignoredAreas: data.IgnoredAreas);

        public static (string Text, Color32 Color, string? Note) Result(ActorID actor, in NavAgentData data)
        {
            string type = NavigationProjectSettings.Active.AgentTypeName(data.AgentType);
            if (!Navigation.IsAvailable)
                return ("Unavailable", NavigationFields.Bad, NavigationRuntime.Missing);
            Find(actor, data);
            if (_path.Status == NavPathStatus.Complete)
                return ("Reaches Target", NavigationFields.Good, null);
            if (_path.Status == NavPathStatus.Partial)
                return ("Partial", NavigationFields.Warn, $"{type} can't get to the target. The path stops at the closest point.");
            uint? other = null;
            bool own = false;
            foreach (ActorID surface in NavigationBaker.Surfaces())
            {
                if (Navigation.GetInfo(Navigation.SurfaceNavmesh(surface)).TileCount == 0)
                    continue;
                uint baked = ComponentData.Get<NavSurfaceData>(surface).AgentType;
                own |= baked == data.AgentType;
                other ??= baked;
            }
            return own ? ("Off the Navmesh", NavigationFields.Warn, "The agent isn't on the navmesh.")
                : other is { } found ? ("No Navmesh", NavigationFields.Warn, $"The navmesh is for {NavigationProjectSettings.Active.AgentTypeName(found)}. Add a Nav Surface for {type}.")
                : ("No Navmesh", NavigationFields.Warn, "Bake a Nav Surface first.");
        }
    }

    public sealed class NavAgentPreview : IComponentPreview, ICardBadges
    {
        private string? _note;

        public string ComponentType => typeof(NavAgent).FullName!;
        public string Title => PlayMode.IsActive ? "Agent" : "Path Test";
        public Icon Icon => Icon.Move;

        public void AddBadges(ActorID actor)
        {
            _note = null;
            if (!ComponentData.TryGet(actor, out NavAgentData data) || !Transform.Exists(actor))
                return;
            if (PlayMode.IsActive)
            {
                NavAgentStatus status = Navigation.StatusOf(actor);
                Gui.CardBadge(status == NavAgentStatus.OffNavmesh ? "Off the Navmesh" : status.ToString(),
                    status is NavAgentStatus.OffNavmesh or NavAgentStatus.Unreachable ? NavigationFields.Warn : status == NavAgentStatus.Idle ? Style.Color(StyleColor.TextDim) : NavigationFields.Good);
                return;
            }
            (string text, Color32 color, _note) = NavPathTest.Result(actor, data);
            Gui.CardBadge(text, color);
        }

        public void OnGUI(ActorID actor, object component)
        {
            if (!ComponentData.Has<NavAgentData>(actor) || !Transform.Exists(actor))
                return;
            if (PlayMode.IsActive)
            {
                NavigationFields.Note("The game moves it now. Stop playing to test paths.");
                return;
            }
            NavigationFields.Note("Drag the target in the Scene view. Only a test in the editor: the game calls MoveTo.");
            Vector3 target = NavPathTest.TargetOf(actor);
            if (NavigationFields.Point("Target", ref target))
                NavPathTest.SetTarget(actor, target);
            NavPath path = NavPathTest.Path;
            if (path.Status != NavPathStatus.None)
            {
                Gui.PropertyLabel("Length", FormattableString.Invariant($"{path.Length:0.00} m"));
                Gui.PropertyLabel("Cost", FormattableString.Invariant($"{path.Cost:0.00}"));
                Gui.Tooltip("Length times the cost of the areas it crosses");
                if (path.LinkCount > 0)
                    Gui.PropertyLabel("Uses", path.LinkCount == 1 ? "1 Nav Link" : $"{path.LinkCount} Nav Links");
            }
            if (_note is not null)
                NavigationFields.Note(_note, true);
        }
    }

    public sealed class NavLinkEditor : IComponentDataEditor, ICardBadges
    {
        private static readonly string[] _directions = { "One Way", "Both Ways" };

        public string DataType => typeof(NavLinkData).FullName!;

        public void AddBadges(ActorID actor)
        {
            if (State(actor, out _) is { } connected)
                Gui.CardBadge(connected ? "Connected" : "Not Connected", connected ? NavigationFields.Good : NavigationFields.Warn);
        }

        // Whether both ends stand on one navmesh; null when nothing is baked. type is the one that was looked for.
        internal static bool? State(ActorID actor, out uint type)
        {
            type = 0;
            if (!Navigation.IsAvailable || !Transform.Exists(actor) || !ComponentData.TryGet(actor, out NavLinkData link))
                return null;
            (Vector3 start, Vector3 end) = Ends(actor, link);
            bool? connected = null;
            foreach (ActorID surface in NavigationBaker.Surfaces())
            {
                uint navmesh = Navigation.SurfaceNavmesh(surface);
                if (Navigation.GetInfo(navmesh).TileCount == 0)
                    continue;
                uint baked = ComponentData.Get<NavSurfaceData>(surface).AgentType;
                if (connected is null)
                    type = baked;
                float reach = NavigationProjectSettings.Active.AgentType(baked)?.Radius ?? 0.4f;
                if (Navigation.SampleNavmesh(navmesh, start, out _, reach) && Navigation.SampleNavmesh(navmesh, end, out _, reach))
                    return true;
                connected = false;
            }
            return connected;
        }

        internal static (Vector3 Start, Vector3 End) Ends(ActorID actor, in NavLinkData link)
        {
            Matrix4x4 world = Transform.Of(actor).LocalToWorld;
            System.Numerics.Matrix4x4 matrix = System.Runtime.CompilerServices.Unsafe.BitCast<Matrix4x4, System.Numerics.Matrix4x4>(world);
            return (GizmoMath.V(System.Numerics.Vector3.Transform(GizmoMath.V(link.Start), matrix)), GizmoMath.V(System.Numerics.Vector3.Transform(GizmoMath.V(link.End), matrix)));
        }

        public object OnGUI(ActorID actor, object data)
        {
            NavLinkData link = NavigationFields.Read(data, NavLinkData.Default);
            Vector3 start = link.Start, end = link.End;
            if (NavigationFields.Point("Start", ref start, "Local to the actor. Drag it in the Scene view"))
                link.Start = start;
            if (NavigationFields.Point("End", ref end, "Local to the actor. Drag it in the Scene view"))
                link.End = end;
            int direction = (int)link.Direction;
            if (NavigationFields.Radio("Direction", ref direction, _directions))
                link.Direction = (NavLinkDirection)direction;
            NavigationFields.Area(ref link.Area, false, "Its cost and which agents may use it");
            if (State(actor, out uint type) == false)
                NavigationFields.Note($"An end isn't on the {NavigationProjectSettings.Active.AgentTypeName(type)} navmesh, so agents skip this link.", true);
            return NavigationFields.Back(data, link);
        }
    }

    public sealed class NavObstacleEditor : IComponentDataEditor
    {
        private static readonly string[] _shapes = { "Box", "Cylinder" };

        public string DataType => typeof(NavObstacleData).FullName!;

        public object OnGUI(ActorID actor, object data)
        {
            NavObstacleData obstacle = NavigationFields.Read(data, NavObstacleData.Default);
            int shape = (int)obstacle.Shape;
            if (NavigationFields.Radio("Shape", ref shape, _shapes))
                obstacle.Shape = (NavObstacleShape)shape;
            if (obstacle.Shape == NavObstacleShape.Box)
            {
                Vector3 size = obstacle.Size;
                if (NavigationFields.Point("Size", ref size, "The full extent on each axis, in metres", true))
                    obstacle.Size = size;
            }
            else
            {
                NavigationFields.Number("Radius", ref obstacle.Radius, "m");
                NavigationFields.Number("Height", ref obstacle.Height, "m");
            }
            NavigationFields.Note("Cuts a hole in the navmesh while the game runs. No bake is needed.");
            return NavigationFields.Back(data, obstacle);
        }
    }

    public sealed class NavAreaEditor : IComponentDataEditor
    {
        public string DataType => typeof(NavAreaData).FullName!;

        public object OnGUI(ActorID actor, object data)
        {
            NavAreaData area = NavigationFields.Read(data, NavAreaData.Default);
            NavigationFields.Area(ref area.Area, true, null);
            Vector3 size = area.Size;
            if (NavigationFields.Point("Size", ref size, "The full extent on each axis, in metres", true))
                area.Size = size;
            NavigationFields.Note(area.Area == NavigationProjectSettings.NotWalkable ? "Agents never enter it."
                : FormattableString.Invariant($"Costs {NavigationProjectSettings.Active.Area(area.Area)?.Cost ?? 1.0f:0.00} per metre. Change that in Project Settings."));
            return NavigationFields.Back(data, area);
        }
    }
}
