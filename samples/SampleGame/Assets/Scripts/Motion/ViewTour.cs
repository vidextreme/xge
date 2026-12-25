using xg;
using xg.math;

namespace SampleGame
{
    // Moves its actor (a camera) from one viewpoint to the next and starts over after the last. The viewpoints are the
    // children of the actor in Viewpoints, in Hierarchy order: move or turn one to change what the camera shows. See
    // Main Camera in Scenes/LightsAndShadows.
    [ComponentIcon("Camera", Color = "#5BC27A")]
    [ComponentDescription("Moves its actor through the children of Viewpoints during play, and stops at each one for a while.")]
    [RequireComponent(typeof(Transform))]
    public sealed class ViewTour : Component, IComponentUpdate<ViewTour>, IDrawGizmos
    {
        [Tooltip("The parent of the viewpoints (drag it here from the Hierarchy)")]
        public ComponentRef<Transform> Viewpoints = new();

        [NotchTags("s")]
        [Tooltip("How long it stays at a viewpoint")]
        public float Stay = 4.0f;

        [NotchTags("s")]
        [Tooltip("How long it takes to the next viewpoint")]
        public float Travel = 4.0f;

        private readonly List<ActorID> _views = new();
        private int _index;
        private float _time;

        public static void OnUpdate(ViewTour component, float deltaTime) => component.Move(deltaTime);

        private void Move(float deltaTime)
        {
            if (Transform is not { } transform || !FindViews())
                return;
            _time += deltaTime;
            if (_time >= Stay + Travel)
            {
                _time = 0.0f;
                _index++;
            }
            Transform from = Transform.Of(_views[_index % _views.Count]);
            Transform to = Transform.Of(_views[(_index + 1) % _views.Count]);
            float t = Travel > 0.0f ? Math.Clamp((_time - Stay) / Travel, 0.0f, 1.0f) : 0.0f;
            t = t * t * (3.0f - 2.0f * t);
            transform.Position = from.Position + (to.Position - from.Position) * t;
            transform.Rotation = Quaternion.Slerp(from.Rotation, to.Rotation, t);
        }

        private bool FindViews()
        {
            _views.Clear();
            if (Viewpoints.Value is not { IsValid: true } parent)
                return false;
            ActorTree.GetChildren(parent.ActorID, _views);
            _views.RemoveAll(view => !Transform.Exists(view));
            return _views.Count > 0;
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!FindViews())
                return;
            Gizmos.Color = new Color(0.36f, 0.76f, 0.48f, context.IsSelected ? 1.0f : 0.4f);
            for (int i = 0; i < _views.Count; i++)
                Gizmos.DrawLine(Transform.Of(_views[i]).Position, Transform.Of(_views[(i + 1) % _views.Count]).Position);
        }
    }
}
