using xg;
using xg.math;

namespace SampleGame
{
    // The controls of the ball game, bound in Controls/Ball.xck. Drag is held to look around with the mouse; Turn does the
    // same with the right stick or the arrow keys.
    [Controls]
    public enum BallControlID
    {
        [Bind("Composite/WASD", "Gamepad/LeftStick")] Move,
        [Bind("Mouse/Delta")] Look,
        [Bind("Mouse/Right")] Drag,
        [Bind("Composite/Arrows", "Gamepad/RightStick")] Turn,
        [Bind("Keyboard/R", "Gamepad/North")] Respawn,
    }

    // Rolls its rigid body with the Move control, relative to the main camera. The push is a torque, so the grip of the
    // floor's physics material matters: Ice is slippery. A smaller direct push keeps some control in the air. See Ball in
    // Scenes/KatamariDemoSee.
    [ComponentIcon("Game")]
    [ComponentDescription("Rolls its Rigid Body with a Control Profile (.xck) for BallControlID, and puts it back at the last checkpoint.")]
    [RequireComponent(typeof(RigidBody))]
    [RequireComponent(typeof(ColliderShape))]
    [RequireComponent(typeof(AudioSource))]
    public sealed class RollingBall : Component, IComponentUpdate<RollingBall>, IComponentFixedUpdate<RollingBall>
    {
        [AssetType("controls")]
        [Tooltip("A control profile made for BallControlID")]
        public AssetReference Controls;

        [NotchTags("m/s²")]
        [Tooltip("How hard it speeds up by rolling")]
        public float Acceleration = 7.0f;

        [NotchTags("m/s²")]
        [Tooltip("A direct push that works without grip too, on ice and in the air")]
        public float AirAcceleration = 2.5f;

        [NotchTags("m/s")]
        public float MaxSpeed = 8.0f;

        public AudioEvent RespawnSound;

        // A solid sphere turns 2/7 of a rolling torque into speed.
        private const float RollingShare = 2.0f / 7.0f;

        private ControlProfile<BallControlID>? _controls;
        private ControlActivation _activation;
        private Vector3 _push;
        private Vector3 _checkpoint;
        private bool _started;

        public float Radius => GetComponent<ColliderShape>()?.Radius ?? 0.5f;

        // Whether the Move control is in use.
        public bool IsSteered => _push.Length() > 0.01f;

        // The ball an actor id belongs to, or null: what the course's triggers ask about whoever entered them.
        public static RollingBall? Of(ActorID id) =>
            ActorRegistry.TryGet(id, out Actor? actor) ? actor.GetComponent<RollingBall>() : null;

        public static void OnUpdate(RollingBall self, float deltaTime) => self.Steer();

        public static void OnFixedUpdate(RollingBall self, float fixedDeltaTime) => self.Push();

        private void Steer()
        {
            if (Transform is not { } transform || GetComponent<RigidBody>() is not { } body)
                return;
            if (!_started)
            {
                _started = true;
                _checkpoint = transform.Position - new Vector3(0.0f, Radius, 0.0f);
            }
            if (_controls is null)
            {
                _controls = ControlProfile<BallControlID>.Load(Controls);
                _controls.BindPressed(BallControlID.Respawn, Respawn);
                _activation = _controls.Push(ControlMode.Shared);
            }
            Vector2 move = _controls.Axis2(BallControlID.Move);
            Vector3 forward = Camera.Main is var camera && Transform.Exists(camera) ? Transform.Of(camera).Rotation.Forward() : Vector3.Forward();
            forward = new Vector3(forward.x, 0.0f, forward.z).Normalized();
            _push = new Vector3(forward.z, 0.0f, -forward.x) * move.x + forward * move.y;
            if (_push.Length() > 1.0f)
                _push = _push.Normalized();

            float speed = body.Velocity.Length();
            if (GetComponent<AudioSource>() is { } source)
            {
                float roll = Math.Clamp(speed / MaxSpeed, 0.0f, 1.2f);
                source.Volume = roll * 0.7f;
                source.Pitch = 0.6f + roll * 0.6f;
            }
        }

        private void Push()
        {
            float strength = _push.Length();
            if (strength < 0.01f || GetComponent<RigidBody>() is not { } body)
                return;
            if (Vector3.Dot(body.Velocity, _push) / strength >= MaxSpeed)
                return;
            Vector3 axis = new(_push.z, 0.0f, -_push.x);
            body.AddTorque(axis * (Acceleration / (RollingShare * Radius)), PhysicsForceMode.Acceleration);
            body.AddForce(_push * AirAcceleration, PhysicsForceMode.Acceleration);
        }

        // floor is where the ball stands when it comes back; the ball may have grown since then.
        public void SetCheckpoint(Vector3 floor) => _checkpoint = floor;

        public void Respawn()
        {
            if (Transform is not { } transform || GetComponent<RigidBody>() is not { } body)
                return;
            transform.Position = _checkpoint + new Vector3(0.0f, Radius + 0.05f, 0.0f);
            body.Teleport();
            body.Velocity = default;
            body.AngularVelocity = default;
            RespawnSound.Play();
            Debug.Log("[Project] Ball is back at the checkpoint");
        }

        protected override void OnDetached()
        {
            _activation.Dispose();
            _controls = null;
        }
    }
}
