// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Selecting actors by clicking in the Scene view: a light by its marker, unless a model hides it there, else the nearest
    // model box.
    internal static class ScenePicking
    {
        public static ActorID ActorAt(SceneViewContext view, Vector2 position)
        {
            ViewRay ray = view.Projector(Rect.FromXYWH(0.0f, 0.0f, view.ViewRect.Width, view.ViewRect.Height)).RayAt(position);
            Vector3 origin = GizmoMath.V(ray.Origin);
            Vector3 direction = GizmoMath.V(ray.Direction).Normalized();
            SceneQuery query = new();
            List<SceneHit> hits = query.Raycast(origin, direction, view.FarZ, IsShown);
            ActorID light = LightAt(query, hits, view.CameraPosition, origin, direction);
            if (light.Value != ActorID.InvalidID.Value)
                return light;
            return hits.Count > 0 ? hits[0].Actor : ActorID.InvalidID;
        }

        private static bool IsShown(ActorID actor) => ActorEditorState.ShowHidden || !ActorEditorState.IsHiddenInHierarchy(actor);

        // The nearest light whose marker is under the ray and in sight.
        private static ActorID LightAt(SceneQuery query, List<SceneHit> hits, Vector3 camera, Vector3 origin, Vector3 direction)
        {
            List<(ActorID Actor, float Distance)> lights = new();
            Span<LightData> data = ComponentData.All<LightData>(out ReadOnlySpan<ActorID> owners);
            for (int i = 0; i < data.Length; i++)
                if (Transform.Exists(owners[i]) && IsShown(owners[i])
                    && Light.RaycastMarker(data[i], Transform.Of(owners[i]).World, camera, origin, direction, out float distance))
                    lights.Add((owners[i], distance));
            if (lights.Count == 0)
                return ActorID.InvalidID;
            lights.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            try
            {
                foreach ((ActorID actor, float distance) in lights)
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
