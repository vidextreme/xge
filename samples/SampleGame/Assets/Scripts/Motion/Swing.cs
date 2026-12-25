using xg;
using xg.math;

namespace SampleGame
{
    // Turns its actor back and forth around the rotation it had when play started. The actor's position is the pivot,
    // so a lamp hangs as a child below it: see Pendant and Searchlight in Scenes/LightsAndShadows.
    [ComponentIcon("Rotate", Color = "#60C0A0")]
    [ComponentDescription("Swings its actor back and forth during play, like a pendulum or a searchlight. Children swing with it.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Swing : Component, IComponentUpdate<Swing>
    {
        [NotchTags("deg")]
        [Tooltip("How far it turns to each side, around each of its own axes")]
        public Vector3 Angles = new(0.0f, 0.0f, 15.0f);

        [NotchTags("Hz")]
        [Tooltip("Swings per second")]
        public float Frequency = 0.3f;

        [Angle]
        [Tooltip("Where in the swing it starts")]
        public float Phase;

        private Quaternion _rest;
        private bool _started;
        private float _time;

        public static void OnUpdate(Swing component, float deltaTime)
        {
            if (component.Transform is not { } transform)
                return;
            if (!component._started)
            {
                component._started = true;
                component._rest = transform.LocalRotation;
            }
            component._time += deltaTime;
            float swing = MathF.Sin((component._time * component.Frequency * 360.0f + component.Phase) * MathF.PI / 180.0f);
            transform.LocalRotation = component._rest * Transform.FromEuler(component.Angles * swing);
        }
    }
}
