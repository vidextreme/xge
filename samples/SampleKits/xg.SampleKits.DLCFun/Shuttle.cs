using xg;
using xg.math;

namespace xg.SampleKits.DLCFun
{
    // Moves a platform from its place to a second point and back, resting at both ends. The Rigid Body is kinematic and moves
    // at the fixed rate, so it carries what stands on it. Give several parts (floor, rails) the same values and they move as
    // one.
    [ComponentIcon("Move", Color = "#5BC2B0")]
    [ComponentDescription("Moves its kinematic Rigid Body between two points, with a rest at both ends.")]
    [RequireComponent(typeof(RigidBody))]
    public sealed class Shuttle : Component, IComponentFixedUpdate<Shuttle>, IDrawGizmos
    {
        [Tooltip("The second point, from its place in the scene")]
        public Vector3 Travel = new(8.0f, 0.0f, 0.0f);

        [NotchTags("s")]
        [Tooltip("One way")]
        public float Duration = 4.0f;

        [NotchTags("s")]
        [Tooltip("At both ends")]
        public float Rest = 2.0f;

        private Vector3? _from;
        private float _time;

        public static void OnFixedUpdate(Shuttle self, float fixedDeltaTime)
        {
            if (self.Transform is not { } transform)
                return;
            self._from ??= transform.LocalPosition;
            self._time += fixedDeltaTime;
            float leg = MathF.Max(self.Duration, 0.1f) + MathF.Max(self.Rest, 0.0f);
            float t = self._time % (2.0f * leg);
            bool back = t >= leg;
            float way = Math.Clamp(((back ? t - leg : t) - self.Rest) / MathF.Max(self.Duration, 0.1f), 0.0f, 1.0f);
            way = way * way * (3.0f - 2.0f * way);
            transform.LocalPosition = self._from.Value + self.Travel * (back ? 1.0f - way : way);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (Transform is not { } transform)
                return;
            Vector3 from = _from ?? transform.Position;
            Gizmos.Color = new Color(0.36f, 0.76f, 0.69f, context.IsSelected ? 1.0f : 0.4f);
            Gizmos.DrawLine(from, from + Travel);
        }
    }
}
