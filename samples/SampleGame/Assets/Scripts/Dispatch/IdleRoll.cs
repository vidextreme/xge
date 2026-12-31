using xg;
using xg.math;

namespace SampleGame
{
    // Keeps Scenes/PigeonSquare moving while nobody plays: when a RollingBall has stood still for a while, it rolls to a
    // random place on the square. Using the ball's controls stops it at once.
    [ComponentIcon("Rotate")]
    [ComponentDescription("Rolls a Rolling Ball to random places while nobody steers it.")]
    [RequireComponent(typeof(RollingBall))]
    [RequireComponent(typeof(RigidBody))]
    public sealed class IdleRoll : Component, IComponentFixedUpdate<IdleRoll>
    {
        [NotchTags("s")]
        [Tooltip("How long nobody steers before it starts")]
        public float Wait = 3.0f;

        [NotchTags("m")]
        [Tooltip("How far from the middle it goes")]
        public float Range = 22.0f;

        [NotchTags("m/s")]
        public float Speed = 6.0f;

        private readonly Random _random = new(7);
        private Vector3 _goal;
        private float _sinceSteered;
        private float _toNext;

        public static void OnFixedUpdate(IdleRoll self, float fixedDeltaTime) => self.Roll(fixedDeltaTime);

        private void Roll(float dt)
        {
            if (Transform is not { } transform || GetComponent<RigidBody>() is not { } body)
                return;
            _sinceSteered = GetComponent<RollingBall>()?.IsSteered == true ? 0.0f : _sinceSteered + dt;
            if (_sinceSteered < Wait)
                return;
            _toNext -= dt;
            Vector3 way = _goal - transform.Position;
            way.y = 0.0f;
            if (_toNext <= 0.0f || way.Length() < 2.0f)
            {
                float angle = _random.NextSingle() * MathF.Tau;
                float distance = Range * (0.4f + 0.6f * _random.NextSingle());
                _goal = new Vector3(MathF.Sin(angle) * distance, 0.0f, MathF.Cos(angle) * distance);
                _toNext = 7.0f;
                return;
            }
            Vector3 wanted = way.Normalized() * Speed - body.Velocity;
            wanted.y = 0.0f;
            body.AddForce(wanted * 1.5f, PhysicsForceMode.Acceleration);
        }
    }
}
