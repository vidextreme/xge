using xg;
using xg.math;

namespace xg.SampleKits.DLCFun
{
    // A tile that shakes when something touches it, falls, and comes back up after a while. Its Rigid Body is kinematic, so
    // the fall is moved by hand at the fixed rate and what stands on it isn't thrown.
    [ComponentIcon("Blocks", Color = "#B98A5A")]
    [ComponentDescription("Shakes when touched, falls away, and comes back after a few seconds. Needs a kinematic Rigid Body.")]
    [RequireComponent(typeof(RigidBody))]
    [RequireComponent(typeof(ColliderShape))]
    public sealed class CrumblingTile : Component, IComponentFixedUpdate<CrumblingTile>, IPhysicsContacts
    {
        [NotchTags("s")]
        [Tooltip("How long it holds after the first touch")]
        public float Hold = 0.9f;

        [NotchTags("s")]
        [Tooltip("How long it stays away")]
        public float Away = 3.0f;

        [NotchTags("m")]
        public float Shake = 0.03f;

        public AudioEvent Sound;

        private const float FallTime = 1.2f;
        private const float RiseTime = 0.8f;
        private const float Gravity = 9.81f;

        private Vector3 _home;
        private float _time = -1.0f;

        public void OnContactBegin(in PhysicsContact contact, ActorID other)
        {
            if (_time >= 0.0f || Transform is not { } transform || !ComponentData.Has<RigidBodyData>(other))
                return;
            _home = transform.Position;
            _time = 0.0f;
            Sound.Play(Actor);
        }

        public static void OnFixedUpdate(CrumblingTile self, float fixedDeltaTime)
        {
            if (self._time < 0.0f || self.Transform is not { } transform)
                return;
            self._time += fixedDeltaTime;
            float deepest = 0.5f * Gravity * FallTime * FallTime;
            float t = self._time - self.Hold;
            Vector3 offset = default;
            if (t < 0.0f)
                offset = new Vector3(MathF.Sin(self._time * 70.0f), 0.0f, MathF.Cos(self._time * 57.0f)) * self.Shake;
            else if (t < FallTime)
                offset.y = -0.5f * Gravity * t * t;
            else if (t < FallTime + self.Away)
                offset.y = -deepest;
            else if (t < FallTime + self.Away + RiseTime)
            {
                float left = 1.0f - (t - FallTime - self.Away) / RiseTime;
                offset.y = -deepest * left * left;
            }
            else
                self._time = -1.0f;
            transform.Position = self._home + offset;
        }
    }
}
