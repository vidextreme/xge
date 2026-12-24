using xg;
using xg.math;

namespace SampleGame
{
    // Moves a kinematic body back and forth and turns it, at the fixed rate, so it pushes the ball instead of jumping
    // through it.
    [ComponentIcon("Move", Color = "#C08A5B")]
    [ComponentDescription("Moves its kinematic Rigid Body back and forth, and spins it.")]
    [RequireComponent(typeof(RigidBody))]
    public sealed class MovingObstacle : Component, IComponentFixedUpdate<MovingObstacle>, IDrawGizmos
    {
        [Tooltip("How far it goes from its place in the scene, and back")]
        public Vector3 Travel = new(3.0f, 0.0f, 0.0f);

        [NotchTags("s")]
        [Tooltip("There and back")]
        public float Period = 4.0f;

        [Tooltip("Where in its way it starts, 0 to 1")]
        public float Phase;

        [NotchTags("°/s")]
        [Tooltip("Turn around its Y axis")]
        public float Spin;

        private Vector3? _from;
        private Quaternion _fromRotation;
        private float _time;

        public static void OnFixedUpdate(MovingObstacle self, float fixedDeltaTime)
        {
            if (self.Transform is not { } transform)
                return;
            if (self._from is null)
            {
                self._from = transform.LocalPosition;
                self._fromRotation = transform.LocalRotation;
            }
            self._time += fixedDeltaTime;
            float way = 0.5f - 0.5f * MathF.Cos((self._time / MathF.Max(self.Period, 0.1f) + self.Phase) * 2.0f * MathF.PI);
            Quaternion turn = Transform.FromEuler(new Vector3(0.0f, self.Spin * self._time % 360.0f, 0.0f));
            transform.SetLocal(self._from.Value + self.Travel * way, self._fromRotation * turn, transform.LocalScale);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (Transform is not { } transform)
                return;
            Vector3 from = _from ?? transform.Position;
            Gizmos.Color = new Color(0.75f, 0.54f, 0.36f, context.IsSelected ? 1.0f : 0.4f);
            Gizmos.DrawLine(from, from + Travel);
        }
    }
}
