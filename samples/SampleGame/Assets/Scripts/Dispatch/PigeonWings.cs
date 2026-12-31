using xg;
using xg.math;

namespace SampleGame
{
    // The wings of a pigeon, shown by making its body wide and flat. They are a component of their own, because two functions
    // of the same component never run at the same time: this way the group Wings can run next to AI.
    [ComponentIcon("Game")]
    [ComponentDescription("The wing beat of one pigeon. A Flock adds it when play starts.")]
    public sealed class PigeonWings : Component
    {
        private const float OpenTime = 0.15f;
        private const float BeatsPerSecond = 7.0f;

        private float _open;
        private float _beat;

        public PigeonWings() { }

        // beat is where in the wing beat it starts, from 0 to 1.
        public PigeonWings(float beat) => _beat = beat;

        // Pigeon.Move sets it in the group Animation, which runs after Wings has finished.
        [HideInInspector]
        public bool Flying;

        public Vector3 Size { get; private set; } = new(0.2f, 0.22f, 0.36f);

        [Tick, DispatchGroup("Wings")]
        private void Flap(float dt)
        {
            _open = Math.Clamp(_open + (Flying ? dt : -dt) / OpenTime, 0.0f, 1.0f);
            _beat = (_beat + BeatsPerSecond * dt) % 1.0f;
            float spread = _open * (0.75f + 0.25f * MathF.Cos(_beat * MathF.Tau));
            Size = new Vector3(0.2f + 0.42f * spread, 0.22f - 0.12f * _open, 0.36f);
        }
    }
}
