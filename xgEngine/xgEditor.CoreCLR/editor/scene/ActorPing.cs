// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using V3 = System.Numerics.Vector3;

namespace xgEditor.CoreCLR
{
    // Points an actor out without selecting it: the Hierarchy reveals and blinks its row, and every Scene view draws a
    // blinking bracket around its bounds (an arrow at the edge while it is out of view). Focus also moves the Scene view
    // to it. Reference fields call it through ActorBrowser.
    public static class ActorPing
    {
        // Hook: XG_UI_TEST_PING_SECONDS=<seconds> makes the blink last longer, for screenshots.
        public static readonly float Seconds = float.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_PING_SECONDS"), System.Globalization.CultureInfo.InvariantCulture, out float s) && s > 0.0f ? s : 1.5f;
        private const int Blinks = 3;
        public static readonly Color32 Color = new(90, 200, 255, 255);
        private static long _start;
        private static SceneQuery? _query;
        private static ActorID[] _actors = Array.Empty<ActorID>();
        private static readonly HashSet<ulong> _pinged = new();

        // The first pinged actor (the Hierarchy scrolls to it); InvalidID when a group with no members was pinged.
        public static ActorID Actor => _actors.Length > 0 ? _actors[0] : ActorID.InvalidID;
        public static IReadOnlyList<ActorID> Actors => _actors;
        // The pinged group's id (its row blinks too), or null.
        public static string? GroupId { get; private set; }
        public static string Label { get; private set; } = string.Empty;
        // Changes with every ping, so each Hierarchy reveals the row once.
        public static int Version { get; private set; }

        public static float Elapsed => (Environment.TickCount64 - _start) / 1000.0f;

        public static bool IsActive => Elapsed < Seconds && (GroupId is not null || _actors.Any(a => ActorTree.GetName(a).Length > 0));

        public static bool IsPinged(ulong actor) => _pinged.Contains(actor);

        // 1 at the start of each blink, 0 between them, faded out at the end; steady without animations.
        public static float Pulse => Elapsed >= Seconds ? 0.0f : !UIAnimation.Enabled ? 1.0f : (0.5f + 0.5f * MathF.Cos(Elapsed / 1.5f * Blinks * 2.0f * MathF.PI)) * Fade;

        // 1 until the last quarter second of the blink, then down to 0.
        public static float Fade => !UIAnimation.Enabled ? (Elapsed < Seconds ? 1.0f : 0.0f) : Math.Clamp((Seconds - Elapsed) / 0.375f, 0.0f, 1.0f);

        public static void Ping(ActorID actor)
        {
            if (actor.Value != 0 && ActorTree.GetName(actor).Length > 0)
                Ping(new[] { actor }, ActorTree.GetName(actor), null);
        }

        // Pings several actors as one (a group's members): one marker around them all, every row blinks.
        public static void Ping(IReadOnlyList<ActorID> actors, string label, string? groupId)
        {
            _actors = actors.Where(a => a.Value != 0 && ActorTree.GetName(a).Length > 0).ToArray();
            if (_actors.Length == 0 && groupId is null)
                return;
            _pinged.Clear();
            foreach (ActorID actor in _actors)
                _pinged.Add(actor.Value);
            GroupId = groupId;
            Label = label;
            _start = Environment.TickCount64;
            Version++;
            _query = null;
            Debug.Log($"[Debug] Ping {label}{(_actors.Length > 1 || groupId is not null ? $" ({_actors.Length} actor(s))" : string.Empty)}");
        }

        public static void Focus(ActorID actor)
        {
            if (actor.Value != 0 && ActorTree.GetName(actor).Length > 0)
                Focus(new[] { actor }, ActorTree.GetName(actor), null);
        }

        public static void Focus(IReadOnlyList<ActorID> actors, string label, string? groupId)
        {
            Ping(actors, label, groupId);
            if (_actors.Length > 0 && ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault(p => p.IsOpen) is { } scene)
                scene.FrameActors(_actors, label);
        }

        // The actors' world bounds (with their children): renderer boxes, else their positions, else none.
        public static WorldBounds? BoundsOf(IReadOnlyList<ActorID> actors)
        {
            SceneQuery query = actors == _actors ? _query ??= new SceneQuery(_actors) : new SceneQuery(actors);
            WorldBounds? all = null;
            foreach (ActorID actor in actors)
            {
                WorldBounds? one = null;
                if (query.TryGetBounds(actor, true, out WorldBounds bounds))
                    one = bounds;
                else if (Transform.Exists(actor))
                {
                    Vector3 position = Transform.Of(actor).Position;
                    one = new WorldBounds(position, position);
                }
                if (one is { } b)
                    all = all is { } a ? a.Union(b) : b;
            }
            return all;
        }

        // The Scene view marker: corner brackets around the projected bounds, or an arrow at the view's edge.
        public static void DrawScene(Painter draw, ViewProjector projector, Rect view)
        {
            if (!IsActive || _actors.Length == 0 || BoundsOf(_actors) is not WorldBounds bounds)
                return;
            float pulse = Pulse;
            Color32 color = new(Color.r, Color.g, Color.b, (byte)((90 + 165 * pulse / MathF.Max(Fade, 0.01f)) * Fade));
            string name = Label;
            Vector2 min = new(float.MaxValue, float.MaxValue), max = new(float.MinValue, float.MinValue);
            int projected = 0;
            foreach (Vector3 corner in WorldBox.From(bounds).Corners())
            {
                if (!projector.Project(GizmoMath.V(corner), out Vector2 p))
                    continue;
                projected++;
                min = new Vector2(MathF.Min(min.x, p.x), MathF.Min(min.y, p.y));
                max = new Vector2(MathF.Max(max.x, p.x), MathF.Max(max.y, p.y));
            }
            bool inView = projected == 8 && max.x >= view.min.x && min.x <= view.max.x && max.y >= view.min.y && min.y <= view.max.y;
            if (!inView)
            {
                DrawEdgeArrow(draw, projector, view, bounds.Center, color, name);
                return;
            }
            const float pad = 6.0f;
            Vector2 center = new((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f);
            Vector2 half = new(MathF.Max((max.x - min.x) * 0.5f + pad, 14.0f), MathF.Max((max.y - min.y) * 0.5f + pad, 14.0f));
            Rect box = new(center - half, center + half);
            draw.RectFilled(box, new Color32(Color.r, Color.g, Color.b, (byte)(30 * pulse)), 3.0f);
            float arm = MathF.Min(14.0f, MathF.Min(half.x, half.y));
            DrawBrackets(draw, box, arm, color);
            Vector2 size = Gui.MeasureText(name);
            Rect tag = Rect.FromXYWH(MathF.Round(center.x - size.x * 0.5f - 5.0f), MathF.Round(box.min.y - size.y - 8.0f), size.x + 10.0f, size.y + 4.0f);
            draw.RectFilled(tag, new Color32(16, 17, 20, (byte)(120 + 100 * pulse)), 3.0f);
            draw.Text(new Vector2(tag.min.x + 5.0f, tag.min.y + 2.0f), color, name);
        }

        private static void DrawBrackets(Painter draw, Rect box, float arm, Color32 color)
        {
            Vector2[] corners = [box.min, new(box.max.x, box.min.y), box.max, new(box.min.x, box.max.y)];
            Vector2[] along = [new(1, 0), new(-1, 0), new(-1, 0), new(1, 0)];
            Vector2[] down = [new(0, 1), new(0, 1), new(0, -1), new(0, -1)];
            for (int i = 0; i < 4; i++)
            {
                draw.Line(corners[i], corners[i] + along[i] * arm, color, 2.5f);
                draw.Line(corners[i], corners[i] + down[i] * arm, color, 2.5f);
            }
        }

        private static void DrawEdgeArrow(Painter draw, ViewProjector projector, Rect view, Vector3 target, Color32 color, string name)
        {
            V3 d = GizmoMath.V(target) - projector.Eye;
            Vector2 dir = new(V3.Dot(d, projector.Right), -V3.Dot(d, projector.Up));
            float length = MathF.Sqrt(dir.x * dir.x + dir.y * dir.y);
            if (length < 1e-4f)
                dir = new Vector2(0.0f, 1.0f);
            else
                dir = new Vector2(dir.x / length, dir.y / length);
            Vector2 center = new((view.min.x + view.max.x) * 0.5f, (view.min.y + view.max.y) * 0.5f);
            float inset = 26.0f;
            float sx = MathF.Abs(dir.x) > 1e-4f ? ((view.max.x - view.min.x) * 0.5f - inset) / MathF.Abs(dir.x) : float.MaxValue;
            float sy = MathF.Abs(dir.y) > 1e-4f ? ((view.max.y - view.min.y) * 0.5f - inset) / MathF.Abs(dir.y) : float.MaxValue;
            Vector2 tip = center + dir * MathF.Min(sx, sy);
            Vector2 side = new(-dir.y, dir.x);
            Vector2 back = tip - dir * 16.0f;
            draw.TriangleFilled(tip, back + side * 9.0f, back - side * 9.0f, color);
            Vector2 size = Gui.MeasureText(name);
            Vector2 label = back - dir * (size.x * 0.5f + 12.0f) - new Vector2(size.x * 0.5f, size.y * 0.5f);
            Rect tag = Rect.FromXYWH(MathF.Round(label.x - 5.0f), MathF.Round(label.y - 2.0f), size.x + 10.0f, size.y + 4.0f);
            draw.RectFilled(tag, new Color32(16, 17, 20, 200), 3.0f);
            draw.Text(new Vector2(tag.min.x + 5.0f, tag.min.y + 2.0f), color, name);
        }
    }

    // The editor's actors for actor pickers: each loaded scene's members under the scene, their groups and parents, then
    // the runtime actors. Scene members' keys are "<scene guid>/<actor id>", so Recent and Favorites survive reloads.
    public sealed class EditorActorBrowser : IActorBrowser
    {
        private const string RuntimeSource = "runtime";

        private readonly Dictionary<string, ActorFolder> _folders = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyDictionary<string, ActorFolder> Folders => _folders;

        public IReadOnlyList<ActorChoice> List()
        {
            _folders.Clear();
            List<ActorChoice> list = new();
            List<ActorID> roots = new();
            ActorTree.GetRoots(roots);
            foreach (ActorID root in roots)
                Add(list, root, null);
            return list;
        }

        private void Add(List<ActorChoice> list, ActorID actor, string? parentPath)
        {
            EditorScene? scene = SceneManager.SceneOf(actor);
            string folder = parentPath ?? SourceLabel(scene);
            if (scene is not null && scene.GroupIdOf(actor) is { } groupId)
                folder = AddGroups(scene, groupId, folder);
            string path = $"{folder}/{Clean(ActorTree.GetName(actor))}";
            _folders.TryAdd(path, new ActorFolder(path, ActorTree.GetName(actor), actor, EditorIcons.OfActor(actor)));
            list.Add(new ActorChoice(actor, KeyOf(actor), path, scene?.Guid ?? RuntimeSource, SourceLabel(scene), SourceOrder(scene)));
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
                Add(list, child, path);
        }

        // Appends the group chain (outermost first) to folder, recording each group level.
        private string AddGroups(EditorScene scene, string groupId, string folder)
        {
            List<SceneGroup> chain = new();
            for (SceneGroup? group = scene.FindGroup(groupId); group is not null && chain.Count < 64; group = scene.FindGroup(group.Parent))
                chain.Add(group);
            chain.Reverse();
            foreach (SceneGroup group in chain)
            {
                folder = $"{folder}/{Clean(group.Name)}";
                _folders.TryAdd(folder, new ActorFolder(folder, group.Name, ActorID.InvalidID, EditorIcons.OfGroup(group, false)));
            }
            return folder;
        }

        private static string Clean(string name) => name.Length == 0 ? "Actor" : name.Replace('/', '∕');

        private static string SourceLabel(EditorScene? scene) => scene is null ? "Runtime" : Clean(scene.Name);

        private static int SourceOrder(EditorScene? scene)
        {
            if (scene is null)
                return 1000;
            for (int i = 0; i < SceneManager.Scenes.Count; i++)
                if (SceneManager.Scenes[i] == scene)
                    return i;
            return 999;
        }

        public string KeyOf(ActorID actor) =>
            SceneManager.SceneOf(actor) is { } scene && scene.IdOf(actor) is { } id ? $"{scene.Guid}/{id}" : $"{RuntimeSource}:{(ulong)actor}";

        public ComponentIcon IconOf(ActorID actor) => EditorIcons.OfActor(actor);

        public void Ping(ActorID actor) => ActorPing.Ping(actor);

        public void Focus(ActorID actor) => ActorPing.Focus(actor);
    }
    // Hierarchy menu entries for actors and groups: Show in Scene (blink, Alt+click) and Focus in Scene (blink and frame,
    // double-click). Neither changes the selection.
    public sealed class PingContextMenu : IContextMenuTool
    {
        public string ContextMenuGroup => "Ping";
        public int ContextMenuPriority => -10;
        public bool AllowLocked => true;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == SceneContextMenu.ItemSource && context.Targets.FirstOrDefault() is ActorID
            || context.Source == VisibilityContextMenu.GroupSource && context.Targets.OfType<SceneGroup>().Any()
                ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is ActorID actor)
            {
                menu.Item("Show in Scene", Icon.Eye, () => ActorPing.Ping(actor), tooltip: "Blinks it in the Scene view without selecting it (Alt+click)");
                menu.Item("Focus in Scene", Icon.Scene, () => ActorPing.Focus(actor), tooltip: "Moves the Scene view to it (double-click)");
                return;
            }
            if (context.Targets.OfType<SceneGroup>().FirstOrDefault() is not { } group || context.Targets.OfType<EditorScene>().FirstOrDefault() is not { } scene)
                return;
            bool any = scene.MembersOf(group.Id, true).Count > 0;
            string? why = any ? null : "The group has no actors";
            menu.Item("Show in Scene", Icon.Eye, () => HierarchyPanel.PingGroup(scene, group, false), enabled: any, tooltip: why ?? "Blinks its actors in the Scene view without selecting them (Alt+click)");
            menu.Item("Focus in Scene", Icon.Scene, () => HierarchyPanel.PingGroup(scene, group, true), enabled: any, tooltip: why ?? "Moves the Scene view to its actors (double-click)");
        }
    }
}
