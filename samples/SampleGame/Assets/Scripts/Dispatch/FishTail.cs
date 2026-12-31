using xg;
using xg.math;

namespace SampleGame
{
    // The tail beat of a fish, shown by swinging its whole body a little. It is a component of its own, because two functions
    // of the same component never run at the same time: this way the group Tails can run next to AI.
    [ComponentIcon("Game")]
    [ComponentDescription("The tail beat of one fish. A School adds it when play starts.")]
    public sealed class FishTail : Component
    {
        private float _beat;

        public FishTail() { }

        // beat is where in the tail beat it starts, from 0 to 1.
        public FishTail(float beat) => _beat = beat * MathF.Tau;

        // In metres per second. Fish.Move sets it in the group Animation, which runs after Tails has finished.
        [HideInInspector]
        public float Speed;

        public Quaternion Swing { get; private set; } = Quaternion.Identity;

        [Tick, DispatchGroup("Tails")]
        private void Wag(float dt)
        {
            _beat = (_beat + dt * (6.0f + Speed * 3.0f)) % MathF.Tau;
            Swing = Transform.FromEuler(new Vector3(0.0f, MathF.Sin(_beat) * 14.0f, 0.0f));
        }
    }
}
