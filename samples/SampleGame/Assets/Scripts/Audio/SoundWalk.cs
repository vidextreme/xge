using xg;
using xg.math;

namespace SampleGame
{
    // Walks its actor back and forth between two points and plays a step every stride. The actor also has the scene's
    // AudioListener, so the walk is what you hear: see Walker in Scenes/AudioRooms. Steps are played from code with
    // Audio.Play(event, actor); the event SampleSteps picks one of three clips.
    [ComponentIcon("Move", Color = "#5BC27A")]
    [ComponentDescription("Walks its actor between two points during play and plays an audio event at every step.")]
    [RequireComponent(typeof(Transform))]
    public sealed class SoundWalk : Component, IComponentUpdate<SoundWalk>, IDrawGizmos
    {
        public Vector3 From = new(0.0f, 1.6f, -8.0f);

        public Vector3 To = new(0.0f, 1.6f, 2.5f);

        [NotchTags("m/s")]
        public float Speed = 1.4f;

        [NotchTags("m")]
        [Tooltip("Distance between two steps")]
        public float Stride = 0.7f;

        [NotchTags("s")]
        [Tooltip("How long it waits at each end")]
        public float Rest = 2.0f;

        public AudioEvent Step;

        private bool _back;
        private float _resting;
        private float _walked;

        public static void OnUpdate(SoundWalk component, float deltaTime) => component.Walk(deltaTime);

        private void Walk(float deltaTime)
        {
            if (Transform is not { } transform || (_resting -= deltaTime) > 0.0f)
                return;
            Vector3 goal = _back ? From : To;
            Vector3 way = goal - transform.LocalPosition;
            float left = way.Length();
            float move = Speed * deltaTime;
            if (left <= move)
            {
                transform.LocalPosition = goal;
                _back = !_back;
                _resting = Rest;
                return;
            }
            transform.LocalPosition += way * (move / left);
            transform.LocalRotation = Transform.FromEuler(new Vector3(0.0f, MathF.Atan2(way.x, way.z) * 180.0f / MathF.PI, 0.0f));
            _walked += move;
            if (_walked < Stride)
                return;
            _walked = 0.0f;
            Step.Play(Actor);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            Gizmos.Color = new Color(0.36f, 0.76f, 0.48f, context.IsSelected ? 1.0f : 0.4f);
            Gizmos.DrawLine(From, To);
        }
    }
}
