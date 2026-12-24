using xg;
using xg.math;

namespace SampleGame
{
    // Pushes its rigid body forward for Thrust seconds at the fixed rate, then lets it roll. Logs the first contact with
    // each actor it touches. See Ball in Scenes/Physics; Stop puts every body back. Needs "PhysicsModule": "xgPhysicsJolt"
    // in the engine's gameconfig. RequireComponent matters: without it, GetComponent finds no RigidBody that the
    // scene brought along.
    [RequireComponent(typeof(RigidBody))]
    public sealed class Launcher : Component, IComponentFixedUpdate<Launcher>, IPhysicsContacts
    {
        public float Force = 220.0f;
        public float Thrust = 0.5f;

        private float _elapsed;
        private readonly HashSet<ulong> _touched = new();

        public static void OnFixedUpdate(Launcher self, float fixedDeltaTime)
        {
            if (self._elapsed >= self.Thrust)
                return;
            self._elapsed += fixedDeltaTime;
            self.GetComponent<RigidBody>()?.AddForce(new Vector3(0.0f, 0.0f, self.Force));
        }

        public void OnContactBegin(in PhysicsContact contact, ActorID other)
        {
            if (_touched.Add(other.Value))
                Debug.Log($"[Project] Ball hit {ActorTree.GetName(other)} at {contact.Point}");
        }
    }
}
