// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using V3 = System.Numerics.Vector3;

namespace xgEditor.CoreCLR
{
    // The navmeshes of the open scenes in the Scene view: outlines, and fine hatching in the colours of their areas. Lines are
    // cached for each tile until its navmesh changes; far tiles get wider hatching, the farthest only their outline.
    internal static class NavigationOverlay
    {
        private const float Lift = 0.04f;
        private const float FineStep = 0.3f;
        private const float WideStep = 1.2f;
        private const float FineDistance = 35.0f;
        private const float WideDistance = 120.0f;
        private const int MaxLines = 120000;

        private sealed class TileLines
        {
            public required NavmeshTile Tile;
            public required V3 Center;
            public required float Radius;
            public required DebugLine[] Edges;
            public required DebugLine[] Box;
            public DebugLine[]? Fine;
            public DebugLine[]? Wide;
        }

        private sealed class Drawn
        {
            public uint Version;
            public uint[]? Colors;
            public NavigationPlane Plane;
            public List<TileLines> Tiles = new();
            public bool Seen;
        }

        private static readonly Dictionary<uint, Drawn> _navmeshes = new();

        public static void Update()
        {
            bool mesh = NavigationGizmos.Shows(NavigationOverlays.Navmesh), tiles = NavigationGizmos.Shows(NavigationOverlays.Tiles);
            ScenePanel? panel = ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault(p => p.IsOpen);
            foreach (Drawn drawn in _navmeshes.Values)
                drawn.Seen = false;
            if (panel is not null && (mesh || tiles) && Navigation.IsAvailable)
            {
                panel.GetCamera(out Vector3 eye, out _, out _, out _);
                int left = MaxLines;
                foreach (ActorID surface in NavigationBaker.Surfaces())
                    if (!ActorEditorState.IsHiddenInHierarchy(surface) || ActorEditorState.ShowHidden)
                        Draw(Navigation.SurfaceNavmesh(surface), ComponentData.Get<NavSurfaceData>(surface).Plane, GizmoMath.V(eye), mesh, tiles, ref left);
            }
            foreach (uint gone in _navmeshes.Where(d => !d.Value.Seen).Select(d => d.Key).ToArray())
                _navmeshes.Remove(gone);
        }

        private static void Draw(uint navmesh, NavigationPlane plane, V3 eye, bool mesh, bool boxes, ref int left)
        {
            uint version = Navigation.GetVersion(navmesh);
            if (navmesh == 0)
                return;
            if (!_navmeshes.TryGetValue(navmesh, out Drawn? drawn))
                _navmeshes[navmesh] = drawn = new Drawn();
            drawn.Seen = true;
            if (drawn.Version != version || drawn.Colors != NavigationGizmos.AreaColors || drawn.Plane != plane)
            {
                drawn.Version = version;
                drawn.Colors = NavigationGizmos.AreaColors;
                drawn.Plane = plane;
                drawn.Tiles = Load(navmesh, plane);
            }
            foreach (TileLines tile in drawn.Tiles)
            {
                if (boxes)
                    Submit(tile.Box, ref left);
                if (!mesh)
                    continue;
                Submit(tile.Edges, ref left);
                float distance = V3.Distance(eye, tile.Center) - tile.Radius;
                if (distance < FineDistance)
                    Submit(tile.Fine ??= Hatch(tile.Tile, plane, FineStep), ref left);
                else if (distance < WideDistance)
                    Submit(tile.Wide ??= Hatch(tile.Tile, plane, WideStep), ref left);
            }
        }

        private static void Submit(DebugLine[] lines, ref int left)
        {
            if (lines.Length == 0 || lines.Length > left)
                return;
            left -= lines.Length;
            DebugDraw.Submit(lines);
        }

        private static List<TileLines> Load(uint navmesh, NavigationPlane plane)
        {
            List<TileLines> tiles = new();
            Vector3 lift = LiftOf(plane);
            for (int i = 0; Navigation.GetTile(navmesh, i) is { } tile; i++)
            {
                Color32 edge = new(142, 200, 245, 255), box = new(200, 200, 200, 90);
                DebugLine[] edges = new DebugLine[tile.Edges.Length / 2];
                for (int e = 0; e < edges.Length; e++)
                    edges[e] = new DebugLine(Add(tile.Edges[e * 2], lift), Add(tile.Edges[e * 2 + 1], lift), edge, DebugLineFlags.SceneOnly);
                V3 min = GizmoMath.V(tile.Min), max = GizmoMath.V(tile.Max);
                Vector3[] corners = plane == NavigationPlane.XZ
                    ? [new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z)]
                    : [new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z)];
                DebugLine[] outline = new DebugLine[4];
                for (int c = 0; c < 4; c++)
                    outline[c] = new DebugLine(Add(corners[c], lift), Add(corners[(c + 1) % 4], lift), box, DebugLineFlags.SceneOnly);
                tiles.Add(new TileLines { Tile = tile, Center = (min + max) * 0.5f, Radius = V3.Distance(min, max) * 0.5f, Edges = edges, Box = outline });
            }
            return tiles;
        }

        // Diagonal lines over each triangle, at the same places in every triangle so they join up.
        private static DebugLine[] Hatch(NavmeshTile tile, NavigationPlane plane, float step)
        {
            List<DebugLine> lines = new();
            Vector3 lift = LiftOf(plane);
            Span<float> along = stackalloc float[3];
            for (int t = 0; t < tile.Areas.Length; t++)
            {
                ReadOnlySpan<Vector3> corners = tile.Triangles.AsSpan(t * 3, 3);
                for (int c = 0; c < 3; c++)
                    along[c] = plane == NavigationPlane.XZ ? corners[c].x + corners[c].z : corners[c].x + corners[c].y;
                float min = MathF.Min(along[0], MathF.Min(along[1], along[2])), max = MathF.Max(along[0], MathF.Max(along[1], along[2]));
                Color32 color = NavigationGizmos.AreaColor(tile.Areas[t]).ToSRGB().ToColor32();
                for (int k = (int)MathF.Ceiling(min / step); k * step <= max; k++)
                {
                    float at = k * step;
                    Vector3 from = default, to = default;
                    int found = 0;
                    for (int c = 0; c < 3 && found < 2; c++)
                    {
                        int n = (c + 1) % 3;
                        float a = along[c], b = along[n];
                        if (a == b || at < MathF.Min(a, b) || at >= MathF.Max(a, b))
                            continue;
                        float s = (at - a) / (b - a);
                        Vector3 p = new(corners[c].x + (corners[n].x - corners[c].x) * s, corners[c].y + (corners[n].y - corners[c].y) * s, corners[c].z + (corners[n].z - corners[c].z) * s);
                        if (found++ == 0)
                            from = p;
                        else
                            to = p;
                    }
                    if (found == 2)
                        lines.Add(new DebugLine(Add(from, lift), Add(to, lift), color, DebugLineFlags.SceneOnly));
                }
            }
            return lines.ToArray();
        }

        private static Vector3 LiftOf(NavigationPlane plane) => plane == NavigationPlane.XZ ? new Vector3(0.0f, Lift, 0.0f) : new Vector3(0.0f, 0.0f, -Lift);

        private static Vector3 Add(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);

        // The selected agent's test path and the names of the colours, over the Scene view.
        public static void DrawScene(Painter draw, SceneViewContext context)
        {
            ViewProjector view = context.Projector(context.ViewRect);
            if (NavigationGizmos.Shows(NavigationOverlays.Paths) && NavPathTest.TryGetAgent(out ActorID actor, out NavAgentData data) && Navigation.IsAvailable)
            {
                NavPathTest.Find(actor, data);
                NavPath path = NavPathTest.Path;
                Color32 color = path.ReachesTarget ? new Color32(126, 232, 160, 255) : new Color32(240, 176, 80, 255);
                for (int i = 1; i < path.Count; i++)
                {
                    V3 from = GizmoMath.V(path.Points[i - 1]), to = GizmoMath.V(path.Points[i]);
                    if (view.Clip(ref from, ref to) && view.Project(from, out Vector2 a) && view.Project(to, out Vector2 b))
                        draw.Line(a, b, color, 3.0f);
                }
                foreach (Vector3 corner in path.Points)
                    if (view.Project(GizmoMath.V(corner), out Vector2 at))
                        draw.CircleFilled(at, 3.5f, color);
            }
            if (NavigationGizmos.Shows(NavigationOverlays.Navmesh) && _navmeshes.Count > 0)
                Legend(draw, context.ViewRect);
        }

        private static void Legend(Painter draw, Rect view)
        {
            HashSet<uint> used = _navmeshes.Values.SelectMany(n => n.Tiles).SelectMany(t => t.Tile.Areas).ToHashSet();
            if (used.Count < 2)
                return;
            float line = Gui.MeasureText("A").y + 2.0f, y = view.max.y - 8.0f - line * used.Count;
            foreach (uint area in used.Order())
            {
                string name = NavigationProjectSettings.Active.AreaName(area);
                draw.RectFilled(Rect.FromXYWH(view.min.x + 10.0f, y + 3.0f, 10.0f, 10.0f), NavigationGizmos.AreaColor(area).ToSRGB().ToColor32(), 2.0f);
                draw.Text(new Vector2(view.min.x + 27.0f, y + 1.0f), new Color32(0, 0, 0, 200), name);
                draw.Text(new Vector2(view.min.x + 26.0f, y), new Color32(220, 220, 220, 255), name);
                y += line;
            }
        }
    }

    // Points of the selected Nav Link (its ends) or Nav Agent (its test target) that are dragged in the Scene view. They follow
    // the colliders under the pointer, and work with any tool.
    internal static class NavigationHandles
    {
        private const float GrabDistance = 9.0f;
        private static readonly Color32 _color = new(232, 162, 76, 255);
        private static readonly Color32 _targetColor = new(126, 232, 160, 255);

        private static int _held = -1;
        private static int _hover = -1;
        private static bool _wasDown;
        private static ActorID _actor;
        private static Vector3 _start;

        // The points: a link's start and end, or the target alone.
        private static bool TryGet(out ActorID actor, out bool isLink, out Vector3 first, out Vector3 second)
        {
            first = second = default;
            isLink = false;
            actor = Selection.Count == 1 ? Selection.ActiveActor : ActorID.InvalidID;
            if (actor == ActorID.InvalidID || !Transform.Exists(actor))
                return false;
            if (ComponentData.TryGet(actor, out NavLinkData link) && AudioPortalHandles.CanEdit(actor))
            {
                isLink = true;
                (first, second) = NavLinkEditor.Ends(actor, link);
                return true;
            }
            if (!NavigationGizmos.Shows(NavigationOverlays.Paths) || !Navigation.IsAvailable || !NavPathTest.TryGetAgent(out _, out _))
                return false;
            first = NavPathTest.TargetOf(actor);
            return true;
        }

        internal static bool TryGetPoint(SceneViewContext context, int handle, out Vector2 point)
        {
            point = default;
            ViewProjector view = context.Projector(Rect.FromXYWH(0.0f, 0.0f, context.ViewRect.Width, context.ViewRect.Height));
            return TryGet(out _, out _, out Vector3 first, out Vector3 second) && view.Project(GizmoMath.V(handle == 0 ? first : second), out point);
        }

        // Before the active tool: true while the pointer is a handle's.
        public static bool Update(SceneViewContext context, Vector2 position, bool down, bool hovered)
        {
            bool pressed = down && !_wasDown;
            _wasDown = down;
            ViewProjector view = context.Projector(Rect.FromXYWH(0.0f, 0.0f, context.ViewRect.Width, context.ViewRect.Height));
            if (!TryGet(out ActorID actor, out bool isLink, out Vector3 first, out Vector3 second) || _held >= 0 && actor.Value != _actor.Value)
            {
                _held = _hover = -1;
                return false;
            }
            if (_held >= 0)
            {
                if (!down)
                    _held = -1;
                else if (Place(view, view.RayAt(position), _held == 0 ? first : second, out Vector3 to))
                    Set(actor, isLink, _held, to);
                return true;
            }
            _hover = !down && hovered || pressed ? Pick(view, position, isLink, first, second) : -1;
            if (!pressed || _hover < 0)
                return false;
            _actor = actor;
            _held = _hover;
            _start = _held == 0 ? first : second;
            return true;
        }

        private static int Pick(in ViewProjector view, Vector2 position, bool isLink, Vector3 first, Vector3 second)
        {
            int best = -1;
            float nearest = GrabDistance * GrabDistance;
            for (int i = 0; i < (isLink ? 2 : 1); i++)
            {
                if (!view.Project(GizmoMath.V(i == 0 ? first : second), out Vector2 at))
                    continue;
                float x = position.x - at.x, y = position.y - at.y;
                if (x * x + y * y < nearest)
                    (nearest, best) = (x * x + y * y, i);
            }
            return best;
        }

        // On the collider under the pointer; in a level view, or where there is none, on a plane through the point.
        private static bool Place(in ViewProjector view, ViewRay ray, Vector3 now, out Vector3 to)
        {
            to = now;
            bool level = MathF.Abs(view.Forward.Y) < 0.2f;
            if (!level && Physics.Raycast(GizmoMath.V(ray.Origin), GizmoMath.V(ray.Direction), out PhysicsHit hit))
            {
                to = hit.Point;
                return true;
            }
            V3 normal = !level ? V3.UnitY : MathF.Abs(view.Forward.Z) >= MathF.Abs(view.Forward.X) ? V3.UnitZ : V3.UnitX;
            if (!GizmoMath.PlanePoint(ray.Origin, ray.Direction, GizmoMath.V(now), normal, out V3 point))
                return false;
            to = GizmoMath.V(point);
            return true;
        }

        private static void Set(ActorID actor, bool isLink, int handle, Vector3 world)
        {
            if (!isLink)
            {
                NavPathTest.SetTarget(actor, world);
                return;
            }
            System.Numerics.Matrix4x4 matrix = System.Runtime.CompilerServices.Unsafe.BitCast<Matrix4x4, System.Numerics.Matrix4x4>(Transform.Of(actor).LocalToWorld);
            if (!GizmoMath.ToLocalPoint(matrix, GizmoMath.V(world), out V3 local))
                return;
            ref NavLinkData link = ref ComponentData.Get<NavLinkData>(actor);
            if (handle == 0)
                link.Start = GizmoMath.V(local);
            else
                link.End = GizmoMath.V(local);
            SceneManager.Touch(SceneManager.SceneOfTree(actor));
        }

        public static void Draw(SceneViewContext context)
        {
            if (!TryGet(out ActorID actor, out bool isLink, out Vector3 first, out Vector3 second))
                return;
            if (_held >= 0 && Gui.KeyPressed(Key.Escape, false))
            {
                Set(actor, isLink, _held, _start);
                _held = -1;
            }
            ViewProjector view = context.Projector(context.ViewRect);
            for (int i = 0; i < (isLink ? 2 : 1); i++)
            {
                if (!view.Project(GizmoMath.V(i == 0 ? first : second), out Vector2 at))
                    continue;
                bool hot = _held == i || _held < 0 && _hover == i;
                context.Draw.CircleFilled(at, 6.0f, hot ? GizmoPainter.Hot : isLink ? _color : _targetColor);
                context.Draw.Circle(at, 6.0f, new Color32(20, 20, 20, 255));
            }
        }
    }
}
