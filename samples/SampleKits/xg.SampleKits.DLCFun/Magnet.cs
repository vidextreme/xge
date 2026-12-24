using xg;
using xg.math;

namespace xg.SampleKits.DLCFun
{
    // Pulls every moving body within its radius, harder the closer it is. A negative Strength pushes instead.
    [ComponentIcon("Sphere", Color = "#E0484A")]
    [ComponentDescription("Pulls moving Rigid Bodies within a radius, or pushes them when Strength is negative.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Magnet : Component, IComponentFixedUpdate<Magnet>, IDrawGizmos
    {
        [NotchTags("m")]
        public float Radius = 5.0f;

        [NotchTags("m/s²")]
        [Tooltip("At the magnet itself; it fades to nothing at the radius. Below 0 it pushes")]
        public float Strength = 12.0f;

        private readonly List<ActorID> _near = new();

        public static void OnFixedUpdate(Magnet self, float fixedDeltaTime)
        {
            if (self.Transform is not { } transform || self.Radius <= 0.0f)
                return;
            Vector3 center = transform.Position;
            Physics.OverlapSphere(center, self.Radius, self._near);
            foreach (ActorID actor in self._near)
            {
                if (actor == self.ActorID || !ComponentData.TryGet(actor, out RigidBodyData body) || body.MotionType != PhysicsMotionType.Dynamic)
                    continue;
                Vector3 way = center - Transform.Of(actor).Position;
                float distance = way.Length();
                if (distance < 0.01f || distance > self.Radius)
                    continue;
                Physics.AddForce(actor, way * (self.Strength * (1.0f - distance / self.Radius) / distance), PhysicsForceMode.Acceleration);
            }
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (Transform is not { } transform)
                return;
            float shade = context.IsSelected ? 1.0f : 0.35f;
            Gizmos.Color = Strength >= 0.0f ? new Color(0.88f, 0.28f, 0.29f, shade) : new Color(0.24f, 0.55f, 0.94f, shade);
            Gizmos.DrawWireSphere(transform.Position, Radius);
        }
    }
}
