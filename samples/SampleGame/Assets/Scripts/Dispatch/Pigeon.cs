using xg;
using xg.math;

namespace SampleGame
{
    // One pigeon of a Flock. It walks and stops as it likes, stays near the others, and flies off when the ball comes close
    // or when a neighbour takes off. Think only changes this pigeon's own fields, so its group AI can be Parallel. Transforms
    // belong to the main thread: Move writes them in Animation.
    [ComponentIcon("Game")]
    [ComponentDescription("One pigeon. A Flock makes them when play starts.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Pigeon : Component
    {
        private const float WalkSpeed = 0.7f;
        private const float FlySpeed = 8.0f;
        private const float AlarmFade = 0.45f;

        private Flock? _flock;
        private PigeonWings? _wings;
        private Bird _state;
        private float _own;
        private float _clock;
        private float _yaw;

        public Bird State => _state;

        public bool Flying => _state.Alarm > 0.1f || _state.Position.y > 0.05f;

        // own is a number from 0 to 1 that makes this pigeon different from the others.
        public void Join(Flock flock, PigeonWings wings, Vector3 position, float own)
        {
            _flock = flock;
            _wings = wings;
            _state.Position = position;
            _own = own;
            _clock = own * 60.0f;
            _yaw = own * 360.0f;
        }

        [Tick, DispatchGroup("AI")]
        private void Think(float dt)
        {
            if (_flock is null || dt <= 0.0f)
                return;
            _clock += dt;
            Vector3 push = _flock.Steer(_state, out float heard);
            bool walking = !Flying;
            _state.Alarm = MathF.Max(_state.Alarm - AlarmFade * dt, heard);
            if (walking && Flying)
                Dispatch.Call(Flock.TakeOff, _flock);
            if (Flying)
                Fly(push, dt);
            else
                Walk(push, dt);
            _state.Position += _state.Velocity * dt;
            if (_state.Position.y < 0.0f)
                _state.Position.y = 0.0f;
        }

        [Tick, DispatchGroup("Animation")]
        private void Move(float dt)
        {
            if (_wings is null || Transform is not { } transform)
                return;
            float tilt = Math.Clamp(_state.Velocity.y * -8.0f, -35.0f, 25.0f);
            transform.SetLocal(_state.Position + new Vector3(0.0f, 0.14f, 0.0f), Transform.FromEuler(new Vector3(tilt, _yaw, 0.0f)), _wings.Size);
            _wings.Flying = Flying;
        }

        private void Walk(Vector3 push, float dt)
        {
            bool resting = MathF.Sin(_clock * (0.5f + _own * 0.5f)) > 0.2f;
            float heading = (_own * 7.0f + MathF.Sin(_clock * 0.13f + _own * 40.0f)) * MathF.PI;
            Vector3 wanted = resting ? default : new Vector3(MathF.Sin(heading), 0.0f, MathF.Cos(heading)) * WalkSpeed;
            _state.Velocity += ((wanted - _state.Velocity) * 3.0f + push) * dt;
            _state.Velocity.y = 0.0f;
            Limit(WalkSpeed * 1.6f);
            Face(300.0f * dt);
        }

        private void Fly(Vector3 push, float dt)
        {
            float height = _state.Alarm > 0.35f ? 2.0f + _own * 3.5f : 0.0f;
            float climb = Math.Clamp((height - _state.Position.y) * 2.5f, -2.5f, 5.0f);
            float speed = _state.Alarm > 0.35f ? FlySpeed : MathF.Max(WalkSpeed, _state.Position.y * 1.5f);
            _state.Velocity += push * (2.0f * dt);
            Limit(speed);
            _state.Velocity.y += (climb - _state.Velocity.y) * MathF.Min(6.0f * dt, 1.0f);
            Face(540.0f * dt);
        }

        private void Limit(float speed)
        {
            float x = _state.Velocity.x, z = _state.Velocity.z;
            float now = MathF.Sqrt(x * x + z * z);
            if (now <= speed)
                return;
            _state.Velocity.x = x * speed / now;
            _state.Velocity.z = z * speed / now;
        }

        private void Face(float degrees)
        {
            float x = _state.Velocity.x, z = _state.Velocity.z;
            if (x * x + z * z < 0.02f)
                return;
            float turn = MathF.Atan2(x, z) * MathX.Rad2Deg - _yaw;
            turn -= MathF.Round(turn / 360.0f) * 360.0f;
            _yaw += Math.Clamp(turn, -degrees, degrees);
        }
    }
}
