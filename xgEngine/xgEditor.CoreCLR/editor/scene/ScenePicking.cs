// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Selecting actors by clicking in the Scene view: a light or a camera by its marker or by the lines that show its
    // range or frustum, unless a model hides them there, else the nearest model box. The lines of a selected light or camera
    // give way to the model behind them.
    internal static class ScenePicking
    {
        private const float LinePixels = 5.0f;
        private static readonly List<DebugLine> _lines = new();

        public static ActorID ActorAt(SceneViewContext view, Vector2 position)
        {
            ViewProjector projector = view.Projector(Rect.FromXYWH(0.0f, 0.0f, view.ViewRect.Width, view.ViewRect.Height));
            ViewRay ray = projector.RayAt(position);
            Vector3 origin = GizmoMath.V(ray.Origin);
            Vector3 direction = GizmoMath.V(ray.Direction).Normalized();
            SceneQuery query = new();
            List<SceneHit> hits = query.Raycast(origin, direction, view.FarZ, IsShown);
            ActorID marker = MarkerAt(query, hits, view.CameraPosition, origin, direction);
            if (marker.Value != ActorID.InvalidID.Value)
                return marker;
            ActorID line = LineAt(query, view, projector, position);
            if (line.Value != ActorID.InvalidID.Value && (hits.Count == 0 || !Selection.Contains(line)))
                return line;
            return hits.Count > 0 ? hits[0].Actor : ActorID.InvalidID;
        }

        // The light or camera with a visible line nearest to the position on screen; those that aren't selected come first.
        private static ActorID LineAt(SceneQuery query, SceneViewContext view, in ViewProjector projector, Vector2 position)
        {
            List<(ActorID Actor, bool Selected, float Pixels, System.Numerics.Vector3 Point)> found = new();
            Span<LightData> data = ComponentData.All<LightData>(out ReadOnlySpan<ActorID> owners);
            for (int i = 0; i < data.Length; i++)
            {
                bool selected = Selection.Contains(owners[i]);
                if ((!selected && !LightGizmos.ShowRanges) || !Transform.Exists(owners[i]) || !IsShown(owners[i]))
                    continue;
                _lines.Clear();
                Light.RangeLines(data[i], Transform.Of(owners[i]).World, view.CameraPosition, _lines);
                foreach (DebugLine line in _lines)
                    if ((line.Flags & DebugLineFlags.NoDepthTest) == 0 && projector.PixelsToSegment(position, new(line.FromX, line.FromY, line.FromZ), new(line.ToX, line.ToY, line.ToZ), out float pixels, out System.Numerics.Vector3 point)
                        && pixels <= LinePixels)
                        found.Add((owners[i], selected, pixels, point));
            }
            Span<CameraData> cameras = ComponentData.All<CameraData>(out ReadOnlySpan<ActorID> cameraOwners);
            Span<(Vector3 From, Vector3 To)> edges = stackalloc (Vector3, Vector3)[CameraGizmos.EdgeCount];
            for (int i = 0; i < cameras.Length; i++)
            {
                if (!CameraGizmos.ShowsFrustum(cameraOwners[i], cameras[i]))
                    continue;
                CameraGizmos.FrustumEdges(Transform.Of(cameraOwners[i]).World, cameras[i], edges);
                foreach ((Vector3 from, Vector3 to) in edges)
                    if (projector.PixelsToSegment(position, GizmoMath.V(from), GizmoMath.V(to), out float pixels, out System.Numerics.Vector3 point) && pixels <= LinePixels)
                        found.Add((cameraOwners[i], Selection.Contains(cameraOwners[i]), pixels, point));
            }
            try
            {
                foreach (var hit in found.OrderBy(f => f.Selected).ThenBy(f => f.Pixels))
                {
                    if (!projector.Project(hit.Point, out Vector2 screen))
                        continue;
                    ViewRay ray = projector.RayAt(screen);
                    Vector3 origin = GizmoMath.V(ray.Origin);
                    Vector3 direction = GizmoMath.V(ray.Direction).Normalized();
                    float distance = System.Numerics.Vector3.Distance(hit.Point, ray.Origin) * 0.999f;
                    if (!IsBlocked(query, query.Raycast(origin, direction, view.FarZ, IsShown), origin, direction, distance))
                        return hit.Actor;
                }
            }
            finally
            {
                SubmeshPick.Reset();
            }
            return ActorID.InvalidID;
        }

        internal static bool IsShown(ActorID actor) => ActorEditorState.ShowHidden || !ActorEditorState.IsHiddenInHierarchy(actor);

        // The nearest light or camera whose marker is under the ray and in sight.
        private static ActorID MarkerAt(SceneQuery query, List<SceneHit> hits, Vector3 camera, Vector3 origin, Vector3 direction)
        {
            List<(ActorID Actor, float Distance)> markers = new();
            Span<LightData> data = ComponentData.All<LightData>(out ReadOnlySpan<ActorID> owners);
            for (int i = 0; i < data.Length; i++)
                if (Transform.Exists(owners[i]) && IsShown(owners[i])
                    && Light.RaycastMarker(data[i], Transform.Of(owners[i]).World, camera, origin, direction, out float distance))
                    markers.Add((owners[i], distance));
            Span<CameraData> cameras = ComponentData.All<CameraData>(out ReadOnlySpan<ActorID> cameraOwners);
            for (int i = 0; i < cameras.Length; i++)
                if (Transform.Exists(cameraOwners[i]) && IsShown(cameraOwners[i])
                    && Camera.RaycastMarker(Transform.Of(cameraOwners[i]).World, camera, origin, direction, out float distance))
                    markers.Add((cameraOwners[i], distance));
            if (markers.Count == 0)
                return ActorID.InvalidID;
            markers.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            try
            {
                foreach ((ActorID actor, float distance) in markers)
                    if (!IsBlocked(query, hits, origin, direction, distance))
                        return actor;
            }
            finally
            {
                SubmeshPick.Reset();
            }
            return ActorID.InvalidID;
        }

        // Whether a model hides the point at distance along the ray: by its triangles, or, when those aren't known, by a box
        // that lies wholly in front of the point.
        private static bool IsBlocked(SceneQuery query, List<SceneHit> hits, Vector3 origin, Vector3 direction, float distance)
        {
            List<SceneHit>? behind = null;
            foreach (SceneHit hit in hits)
            {
                if (hit.Distance >= distance)
                    return false;
                if (SubmeshPick.Blocks(hit.Actor, origin, direction, distance) is { } blocks)
                {
                    if (blocks)
                        return true;
                    continue;
                }
                behind ??= query.Raycast(origin + direction * distance, -direction, distance);
                if (behind.Any(b => b.Actor.Value == hit.Actor.Value))
                    return true;
            }
            return false;
        }

        public static void Pick(SceneViewContext view, Vector2 position)
        {
            ActorID actor = ActorAt(view, position);
            if (actor.Value == ActorID.InvalidID.Value)
                Selection.Clear();
            else
                Selection.Set(actor);
        }
    }

    // The model boxes of the selected actors (and the actors of the selected groups) and their children. Models still
    // loading have no box yet.
    internal static class SelectionBoxes
    {
        private const long RefreshMilliseconds = 1000;

        private static SceneQuery _query = new(Array.Empty<ActorID>());
        private static readonly List<WorldBox> _boxes = new();
        private static int _selection = -1;
        private static ulong _transforms;
        private static long _createdAt;

        public static IReadOnlyList<WorldBox> Current
        {
            get
            {
                long now = Environment.TickCount64;
                bool stale = now - _createdAt >= RefreshMilliseconds && !TransformTool.IsDragging;
                ulong transforms = Transform.CurrentVersion;
                int version = SceneManager.TargetsVersion;
                if (!stale && _selection == version && _transforms == transforms)
                    return _boxes;
                if (stale)
                {
                    _query = new SceneQuery(Array.Empty<ActorID>());
                    _createdAt = now;
                }
                List<ActorID> targets = SceneManager.SelectedActorsAndGroupMembers();
                _query.Refresh(targets);
                _boxes.Clear();
                foreach (ActorID actor in targets)
                    _boxes.AddRange(_query.Boxes(actor, true));
                (_selection, _transforms) = (version, transforms);
                return _boxes;
            }
        }

        public static bool TryGetCenter(out Vector3 center)
        {
            WorldBounds? all = null;
            foreach (WorldBox box in Current)
                all = all?.Union(box.Bounds) ?? box.Bounds;
            center = all?.Center ?? default;
            return all is not null;
        }
    }
}
