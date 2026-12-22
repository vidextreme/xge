using xg;
using xg.math;

namespace SampleGame
{
    // Slides its actor aside while someone is near, like a shop door. Nothing here is about sound: the doorway's Audio
    // Portal sees the door's collider in the opening, so what comes through is muffled until it opens. See Door in
    // Scenes/AudioRooms.
    [ComponentIcon("Transform", Color = "#C08A5B")]
    [ComponentDescription("Slides its actor aside during play while the Visitor is near.")]
    [RequireComponent(typeof(Transform))]
    public sealed class SoundDoor : Component, IComponentUpdate<SoundDoor>
    {
        [Tooltip("Who opens it (drag an actor here from the Hierarchy)")]
        public ComponentRef<Transform> Visitor = new();

        [Tooltip("Where it slides, from its place in the scene")]
        public Vector3 Slide = new(1.3f, 0.0f, 0.0f);

        [NotchTags("m")]
        public float OpenDistance = 3.0f;

        [NotchTags("s")]
        [Tooltip("How long it takes to open or close")]
        public float Duration = 0.8f;

        private Vector3 _closed;
        private bool _started;
        private float _open;

        public static void OnUpdate(SoundDoor component, float deltaTime) => component.Move(deltaTime);

        private void Move(float deltaTime)
        {
            if (Transform is not { } transform)
                return;
            if (!_started)
            {
                _started = true;
                _closed = transform.LocalPosition;
            }
            bool near = Visitor.Value is { } visitor && (visitor.Position - _closed).Length() < OpenDistance;
            float step = deltaTime / MathF.Max(Duration, 0.01f);
            _open = Math.Clamp(_open + (near ? step : -step), 0.0f, 1.0f);
            transform.LocalPosition = _closed + Slide * _open;
        }
    }
}
