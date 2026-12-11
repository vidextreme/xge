using xg;
using xg.math;

namespace xg.SampleKits.Motion
{
    // Runtime kit example. The kit's .xam (Runtime platform, auto referenced) builds this folder into
    // xg.SampleKits.Motion.dll, which project scripts reference without listing it and which ships with the game.
    // Pulse is an ordinary component: Add Component > Pulse on any actor, then press Play to see it grow and shrink
    // around the scale it had when play started.
    [ComponentIcon("Scale")]
    [ComponentDescription("Scales its actor up and down during play, around the scale it had when play started.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Pulse : Component, IComponentUpdate<Pulse>
    {
        [Tooltip("How far the scale swings, as a fraction of the starting scale")]
        public float Amplitude = 0.2f;

        [NotchTags("Hz")]
        [Tooltip("Pulses per second")]
        public float Speed = 1.0f;

        private float _time;
        private Vector3? _baseScale;

        public static void OnUpdate(Pulse component, float deltaTime)
        {
            if (component.Transform is not Transform transform)
                return;
            component._baseScale ??= transform.LocalScale;
            component._time += deltaTime;
            float factor = 1.0f + component.Amplitude * MathF.Sin(component._time * component.Speed * 2.0f * MathF.PI);
            transform.LocalScale = component._baseScale.Value * factor;
        }
    }
}
