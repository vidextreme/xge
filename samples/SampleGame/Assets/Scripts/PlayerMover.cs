using xg;
using xg.math;

namespace SampleGame
{
    // Game input example. [Controls] marks the enum as a set of control IDs, so the editor offers it in Create Control
    // Profile (right-click this script in the Navigator for the quick path). [Bind] seeds each ID's bindings in the new
    // profile; edit them afterwards in the Control Profile Editor. A binding's type comes from its path: Composite/WASD
    // and Gamepad/LeftStick are 2D axes, Keyboard/Space a button. See "Player" in Scenes/Showcase and Controls/Player.xcc.
    [Controls]
    public enum PlayerControlID
    {
        [Bind("Composite/WASD", "Gamepad/LeftStick", "Composite/DPad")] Move,
        [Bind("Keyboard/Space", "Gamepad/South")] Jump,
        [Bind("Keyboard/LeftShift", "Gamepad/RightTrigger")] Sprint,
    }

    // Loads the assigned profile on its first update, pushes it as Shared (other profiles keep working) and reads it by
    // polling: Axis2 for movement, Down for sprint. Jump uses a callback instead; binds made from a component are dropped
    // when it detaches, and OnDetached pops the profile. Moves in play only.
    [ComponentIcon("Game")]
    [ComponentDescription("Moves its actor on the ground plane with the Move control and hops on Jump, from a Control Profile (.xcc) for PlayerControlID.")]
    [RequireComponent(typeof(Transform))]
    public sealed class PlayerMover : Component, IComponentUpdate<PlayerMover>
    {
        [AssetType("controls")]
        [Tooltip("A control profile made for PlayerControlID")]
        public AssetReference Controls;

        [NotchTags("m/s")]
        public float Speed = 3.0f;

        [NotchTags("m")]
        public float JumpHeight = 1.0f;

        private const float JumpTime = 0.6f;

        private ControlProfile<PlayerControlID>? _controls;
        private ControlActivation _activation;
        private float _jump;
        private float _lift;
        private bool _moved;

        public static void OnUpdate(PlayerMover component, float deltaTime) => component.Step(deltaTime);

        private void Step(float deltaTime)
        {
            if (_controls is null)
            {
                _controls = ControlProfile<PlayerControlID>.Load(Controls);
                _controls.BindPressed(PlayerControlID.Jump, Jump);
                _activation = _controls.Push(ControlMode.Shared);
            }
            if (Transform is not Transform transform)
                return;
            Vector2 move = _controls.Axis2(PlayerControlID.Move);
            float speed = Speed * (_controls.Down(PlayerControlID.Sprint) ? 2.0f : 1.0f);
            Vector3 position = transform.LocalPosition;
            position.x += move.x * speed * deltaTime;
            position.z += move.y * speed * deltaTime;
            if (!_moved && move.Length() > 0.0f)
            {
                _moved = true;
                Debug.Log($"[Project] Player moved ({move.x:0.00}, {move.y:0.00})");
            }
            _jump = MathF.Max(_jump - deltaTime, 0.0f);
            float lift = _jump > 0.0f ? MathF.Sin(MathF.PI * (1.0f - _jump / JumpTime)) * JumpHeight : 0.0f;
            position.y += lift - _lift;
            _lift = lift;
            transform.LocalPosition = position;
        }

        private void Jump()
        {
            if (_jump > 0.0f)
                return;
            _jump = JumpTime;
            Debug.Log("[Project] Player jumped");
        }

        protected override void OnDetached()
        {
            _activation.Dispose();
            _controls = null;
        }
    }
}
