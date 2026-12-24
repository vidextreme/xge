using xg;
using xg.math;

namespace SampleGame
{
    // Follows the ball from behind and above. It turns with the Look and Turn controls, swings around behind the ball by
    // itself when they are left alone, backs off as the ball grows, and comes closer when a wall is in the way.
    // It moves in the fixed update, in step with the ball: physics moves the ball at the fixed rate, and a camera that
    // follows at the display's rate makes it look jerky. The controls are read every frame, so no mouse movement is lost.
    [ComponentIcon("Camera")]
    [ComponentDescription("A third person camera for a Rolling Ball.")]
    [RequireComponent(typeof(Transform))]
    public sealed class BallCamera : Component, IComponentUpdate<BallCamera>, IComponentFixedUpdate<BallCamera>
    {
        [Tooltip("The ball (drag it here from the Hierarchy)")]
        public ComponentRef<Transform> Target = new();

        [AssetType("controls")]
        [Tooltip("A control profile made for BallControlID")]
        public AssetReference Controls;

        [NotchTags("m")]
        [Tooltip("Distance to the ball's surface at the start")]
        public float Distance = 4.0f;

        [Tooltip("How much farther it goes, in ball radii")]
        public float DistancePerRadius = 3.0f;

        [NotchTags("°")]
        public float Pitch = 24.0f;

        [NotchTags("°")]
        [Tooltip("Where it looks at the start: 0 is along +Z")]
        public float Yaw;

        [NotchTags("°/s")]
        public float TurnSpeed = 130.0f;

        [Tooltip("Degrees per pixel of mouse movement")]
        public float MouseSpeed = 0.2f;

        [NotchTags("°/s")]
        [Tooltip("How fast it swings around behind the ball. 0 = never")]
        public float FollowSpeed = 70.0f;

        private const uint BallLayer = 1;
        private const uint StickyLayer = 2;

        private ControlProfile<BallControlID>? _controls;
        private ControlActivation _activation;
        private float _sinceLook = 10.0f;
        private float _distance;
        private Vector3 _focus;
        private Vector3 _last;
        private float _lookYaw;
        private float _lookPitch;

        public static void OnUpdate(BallCamera self, float deltaTime) => self.ReadLook(deltaTime);

        public static void OnFixedUpdate(BallCamera self, float fixedDeltaTime) => self.Follow(fixedDeltaTime);

        private void ReadLook(float deltaTime)
        {
            if (_controls is null)
            {
                _controls = ControlProfile<BallControlID>.Load(Controls);
                _activation = _controls.Push(ControlMode.Shared);
            }
            Vector2 turn = _controls.Axis2(BallControlID.Turn) * (TurnSpeed * deltaTime);
            Vector2 look = _controls.Down(BallControlID.Drag) ? _controls.Axis2(BallControlID.Look) * MouseSpeed : default;
            _lookYaw += turn.x + look.x;
            _lookPitch -= look.y + turn.y * 0.6f;
        }

        private void Follow(float deltaTime)
        {
            if (Transform is not { } transform || Target.Value is not { } target || deltaTime <= 0.0f)
                return;
            if (_distance == 0.0f)
                _focus = _last = target.Position;
            Vector3 ball = target.Position;
            Vector3 motion = (ball - _last) * (1.0f / deltaTime);
            _last = ball;
            if (motion.Length() > 60.0f)
            {
                motion = default;
                _focus = ball;
            }

            Turn(deltaTime, motion);

            float radius = ComponentData.TryGet(Target.ID, out ColliderShapeData shape) ? shape.Radius : 0.5f;
            _focus = Vector3.Lerp(_focus, ball, 1.0f - MathF.Exp(-18.0f * deltaTime));
            Quaternion rotation = Transform.FromEuler(new Vector3(Pitch, Yaw, 0.0f));
            Vector3 eye = _focus + new Vector3(0.0f, radius * 0.6f, 0.0f);
            Vector3 back = rotation.Forward() * -1.0f;
            float wanted = Distance + radius * DistancePerRadius;
            uint mask = Physics.AllLayers & ~(1u << (int)BallLayer) & ~(1u << (int)StickyLayer);
            if (Physics.Raycast(eye, back, out PhysicsHit hit, wanted, mask))
                wanted = MathF.Max(hit.Distance - 0.25f, radius + 0.3f);
            float rate = wanted < _distance ? 20.0f : 4.0f;
            _distance = _distance == 0.0f ? wanted : _distance + (wanted - _distance) * (1.0f - MathF.Exp(-rate * deltaTime));
            transform.SetLocal(eye + back * _distance, rotation, transform.LocalScale);
        }

        private void Turn(float deltaTime, Vector3 motion)
        {
            _sinceLook = MathF.Abs(_lookYaw) + MathF.Abs(_lookPitch) > 0.001f ? 0.0f : _sinceLook + deltaTime;
            Pitch = Math.Clamp(Pitch + _lookPitch, 5.0f, 75.0f);
            Yaw += _lookYaw;
            _lookYaw = _lookPitch = 0.0f;
            float speed = MathF.Sqrt(motion.x * motion.x + motion.z * motion.z);
            if (_sinceLook < 1.0f || speed < 1.0f)
                return;
            float away = MathF.Atan2(motion.x, motion.z) - Yaw * MathX.Deg2Rad;
            Yaw += MathF.Sin(away) * FollowSpeed * Math.Clamp(speed / 5.0f, 0.0f, 1.0f) * deltaTime;
        }

        protected override void OnDetached()
        {
            _activation.Dispose();
            _controls = null;
        }
    }
}
