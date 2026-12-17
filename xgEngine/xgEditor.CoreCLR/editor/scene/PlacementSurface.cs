// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    internal enum SurfaceSource
    {
        Collider,
        Bounds,
        Ground,
        Air,
    }

    internal readonly record struct PlacementHit(Vector3 Point, Vector3 Normal, ActorID Actor, SurfaceSource Source)
    {
        public string Describe() => Source switch
        {
            SurfaceSource.Collider => $"on {ActorTree.GetName(Actor)} (collider)",
            SurfaceSource.Bounds => $"on {ActorTree.GetName(Actor)} (bounds)",
            SurfaceSource.Ground => "on the ground",
            _ => "in the air",
        };
    }

    // The surface under a ray for placing assets: physics colliders first (bodies sync every frame in edit mode), then
    // model boxes for scenes without colliders, then the plane y = 0, then a point in front of the camera.
    internal static class PlacementSurface
    {
        private const int MaxSkips = 8;
        private const float SkipEpsilon = 0.01f;
        private const float AirDistance = 10.0f;
        private const long QueryRefreshMilliseconds = 500;

        private static SceneQuery? _query;
        private static long _queryAt;

        public static PlacementHit Find(Vector3 origin, Vector3 direction, float maxDistance, Func<ActorID, bool> ignore)
        {
            Vector3 d = direction.Normalized();
            if (Collider(origin, d, maxDistance, ignore) is { } collider)
                return collider;
            if (Bounds(origin, d, maxDistance, ignore) is { } bounds)
                return bounds;
            if (d.y < -1e-4f && -origin.y / d.y is float t && t > 0.0f && t <= maxDistance * 4.0f)
                return new PlacementHit(new Vector3(origin.x + d.x * t, 0.0f, origin.z + d.z * t), PlacementMath.Up, ActorID.InvalidID, SurfaceSource.Ground);
            return new PlacementHit(origin + d * AirDistance, PlacementMath.Up, ActorID.InvalidID, SurfaceSource.Air);
        }

        // Drops the cached model boxes (a placement ended).
        public static void Reset() => _query = null;

        private static bool Hidden(ActorID actor) => !ActorEditorState.ShowHidden && ActorEditorState.IsHiddenInHierarchy(actor);

        private static PlacementHit? Collider(Vector3 origin, Vector3 d, float maxDistance, Func<ActorID, bool> ignore)
        {
            float left = maxDistance;
            for (int i = 0; i <= MaxSkips && left > 0.0f; i++)
            {
                if (!Physics.Raycast(origin, d, out PhysicsHit hit, left))
                    return null;
                if (!ignore(hit.Actor) && !Hidden(hit.Actor))
                    return new PlacementHit(hit.Point, hit.Normal.Normalized(), hit.Actor, SurfaceSource.Collider);
                origin = hit.Point + d * SkipEpsilon;
                left -= hit.Distance + SkipEpsilon;
            }
            return null;
        }

        private static PlacementHit? Bounds(Vector3 origin, Vector3 d, float maxDistance, Func<ActorID, bool> ignore)
        {
            long now = Environment.TickCount64;
            if (_query is null || now - _queryAt >= QueryRefreshMilliseconds)
            {
                _query = new SceneQuery();
                _queryAt = now;
            }
            List<SceneHit> hits = _query.Raycast(origin, d, maxDistance, actor => !ignore(actor) && !Hidden(actor));
            return hits.Count > 0 ? new PlacementHit(hits[0].Point, hits[0].Normal, hits[0].Actor, SurfaceSource.Bounds) : null;
        }
    }
}
