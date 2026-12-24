using xg;
using xg.math;

namespace xg.SampleKits.DLCFun
{
    // A trigger that throws whatever body rolls over it along the actor's forward direction (blue axis). Tilt the actor up
    // to make it a jump pad. A body that is already faster keeps its speed.
    [ComponentIcon("Move", Color = "#3CB6F0")]
    [ComponentDescription("Throws any moving Rigid Body that enters its trigger along the actor's forward direction.")]
    [RequireComponent(typeof(ColliderShape))]
    public sealed class BoostPad : Component, IPhysicsContacts, IComponentUpdate<BoostPad>, IDrawGizmos
    {
        [NotchTags("m/s")]
        public float Speed = 12.0f;

        [NotchTags("s")]
        [Tooltip("How long it rests after a throw")]
        public float Cooldown = 0.4f;

        public AudioEvent Sound;

        private float _rest;

        public static void OnUpdate(BoostPad self, float deltaTime) => self._rest -= deltaTime;

        public void OnTriggerEnter(in PhysicsContact contact, ActorID other)
        {
            if (_rest > 0.0f || Transform is not { } transform
                || !ComponentData.TryGet(other, out RigidBodyData body) || body.MotionType != PhysicsMotionType.Dynamic)
                return;
            _rest = Cooldown;
            Vector3 way = transform.Rotation.Forward();
            Vector3 velocity = Physics.GetLinearVelocity(other);
            float missing = Speed - Vector3.Dot(velocity, way);
            if (missing > 0.0f)
                Physics.SetLinearVelocity(other, velocity + way * missing);
            Sound.Play(Actor);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (Transform is not { } transform)
                return;
            Gizmos.Color = new Color(0.24f, 0.71f, 0.94f, context.IsSelected ? 1.0f : 0.5f);
            Gizmos.DrawLine(transform.Position, transform.Position + transform.Rotation.Forward() * (Speed * 0.25f));
        }
    }
}
