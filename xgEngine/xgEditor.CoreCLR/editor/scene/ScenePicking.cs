// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Selecting actors by clicking in the Scene view (model boxes, nearest first).
    internal static class ScenePicking
    {
        public static ActorID ActorAt(SceneViewContext view, Vector2 position)
        {
            ViewProjector projector = new(Rect.FromXYWH(0.0f, 0.0f, view.ViewRect.Width, view.ViewRect.Height),
                view.CameraPosition, view.CameraTarget, view.CameraUp, view.FovY);
            List<SceneHit> hits = new SceneQuery().Raycast(view.CameraPosition, GizmoMath.V(projector.Ray(position)), view.FarZ,
                actor => ActorEditorState.ShowHidden || !ActorEditorState.IsHiddenInHierarchy(actor));
            return hits.Count > 0 ? hits[0].Actor : ActorID.InvalidID;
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

    // The model boxes of the selected actors and their children. Models still loading have no box yet.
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
                if (!stale && _selection == Selection.Version && _transforms == transforms)
                    return _boxes;
                if (stale)
                {
                    _query = new SceneQuery(Array.Empty<ActorID>());
                    _createdAt = now;
                }
                _query.Refresh(Selection.Actors);
                _boxes.Clear();
                foreach (ActorID actor in Selection.Actors)
                    _boxes.AddRange(_query.Boxes(actor, true));
                (_selection, _transforms) = (Selection.Version, transforms);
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
