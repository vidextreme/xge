using xg;
using xg.math;

namespace SampleGame
{
    // The shark of Scenes/FishAndShark. It swims after one school for a while, then after the next, and never turns faster
    // than TurnSpeed, so it glides through them in wide curves. Its child named Tail swings from side to side.
    [ComponentIcon("Game")]
    [ComponentDescription("Swims after the schools of a School, one after the other, and swings its child named Tail.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Shark : Component
    {
        [Tooltip("The fish it hunts (drag the School here from the Hierarchy)")]
        public ComponentRef<School> Prey = new();

        [NotchTags("m/s")]
        public float Speed = 5.0f;

        [NotchTags("°/s")]
        public float TurnSpeed = 55.0f;

        [NotchTags("s")]
        [Tooltip("How long it hunts one school")]
        public float HuntTime = 9.0f;

        private float _yaw;
        private float _pitch;
        private float _clock;
        private bool _started;

        [Tick, DispatchGroup("Hunt")]
        private void Swim(float dt)
        {
            if (Transform is not { } transform || Prey.Value is not { } prey)
                return;
            if (!_started)
            {
                _started = true;
                _yaw = transform.LocalEulerAngles.y;
            }
            _clock += dt;
            Vector3 way = prey.LeadOf((int)(_clock / HuntTime) % School.Kinds) - transform.LocalPosition;
            float flat = MathF.Sqrt(way.x * way.x + way.z * way.z);
            float turn = MathF.Atan2(way.x, way.z) * MathX.Rad2Deg - _yaw;
            turn -= MathF.Round(turn / 360.0f) * 360.0f;
            turn = Math.Clamp(turn, -TurnSpeed, TurnSpeed);
            _yaw += turn * dt;
            float climb = Math.Clamp(-MathF.Atan2(way.y, MathF.Max(flat, 3.0f)) * MathX.Rad2Deg, -25.0f, 25.0f);
            _pitch += (climb - _pitch) * MathF.Min(1.5f * dt, 1.0f);

            Quaternion rotation = Transform.FromEuler(new Vector3(_pitch, _yaw, turn * -0.35f));
            transform.SetLocal(transform.LocalPosition + rotation.Forward() * (Speed * dt), rotation, transform.LocalScale);
            if (Actor.FindID("Tail") is { } tail)
                Transform.Of(tail).LocalRotation = Transform.FromEuler(new Vector3(0.0f, MathF.Sin(_clock * 6.0f) * 22.0f, 0.0f));
        }
    }
}
