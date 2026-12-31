using xg;
using xg.math;

namespace SampleGame
{
    // One fish of a School. It stays with its own kind and darts away from the shark. Think only changes this fish's own
    // fields, so its group AI can be Parallel. Transforms belong to the main thread: Move writes them in Animation.
    [ComponentIcon("Game")]
    [ComponentDescription("One fish. A School makes them when play starts.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Fish : Component
    {
        private const float SwimSpeed = 2.6f;
        private const float DartSpeed = 9.0f;

        private School? _school;
        private FishTail? _tail;
        private Swimmer _state;
        private float _own;
        private Quaternion _rotation = Quaternion.Identity;

        public Swimmer State => _state;

        // own is a number from 0 to 1 that makes this fish different from the others.
        public void Join(School school, FishTail tail, int kind, Vector3 position, float own)
        {
            _school = school;
            _tail = tail;
            _state.Kind = kind;
            _state.Position = position;
            _state.Velocity = new Vector3(0.0f, 0.0f, SwimSpeed);
            _own = own;
        }

        [Tick, DispatchGroup("AI")]
        private void Think(float dt)
        {
            if (_school is null || dt <= 0.0f)
                return;
            _state.Velocity += _school.Steer(_state, out float fear) * dt;
            float speed = MathF.Max(_state.Velocity.Length(), 0.01f);
            float wanted = SwimSpeed * (0.85f + _own * 0.3f) + (DartSpeed - SwimSpeed) * MathF.Sqrt(fear);
            speed += (wanted - speed) * MathF.Min((fear > 0.0f ? 8.0f : 1.5f) * dt, 1.0f);
            _state.Velocity = _state.Velocity.Normalized() * speed;
            _state.Velocity.y *= 1.0f - MathF.Min(0.8f * dt, 1.0f);
            _state.Position += _state.Velocity * dt;

            float yaw = MathF.Atan2(_state.Velocity.x, _state.Velocity.z) * MathX.Rad2Deg;
            float pitch = -MathF.Asin(Math.Clamp(_state.Velocity.y / speed, -1.0f, 1.0f)) * MathX.Rad2Deg;
            _rotation = Transform.FromEuler(new Vector3(pitch, yaw, 0.0f));
        }

        [Tick, DispatchGroup("Animation")]
        private void Move(float dt)
        {
            if (_tail is null || Transform is not { } transform)
                return;
            float size = 0.8f + _own * 0.4f;
            transform.SetLocal(_state.Position, _rotation * _tail.Swing, new Vector3(0.12f, 0.24f, 0.55f) * size);
            _tail.Speed = _state.Velocity.Length();
        }
    }
}
