using xg;
using xg.math;

namespace SampleGame
{
    // Physics from code, made when the scripts load: an invisible ground collider under the Floor, a pyramid of red
    // crates (ColliderShape + RigidBody) and a blue ball with a Launcher. Press Play: the ball is pushed into the pyramid from
    // OnFixedUpdate and logs what it hits through IPhysicsContacts. Needs "PhysicsModule": "xgPhysicsJolt" in the
    // engine's gameconfig; without it everything stays where it was placed. Stop puts every body back.
    public static class PhysicsPlayground
    {
        private static readonly AssetReference _cube = AssetReference.FromText("9060820164184503952b088bf330dba4");
        private static readonly AssetReference _sphere = AssetReference.FromText("6ecd9a902f4047f2b09ecd1ba9b51dbf");
        private static readonly AssetReference _red = AssetReference.FromText("8bf14d2e274d44d9a81e4533a613f5de");
        private static readonly AssetReference _blue = AssetReference.FromText("3f07a05f8ea24328899d85e525f8f845");
        private static readonly List<Actor> _actors = new();

        [GameInit]
        public static void Init()
        {
            Actor ground = Track(Actor.Create("Physics Ground"));
            ground.AddTransform().LocalPosition = new Vector3(0.0f, -0.5f, 0.0f);
            ground.AddComponent<ColliderShape>().Size = new Vector3(30.0f, 1.0f, 30.0f);

            Vector3 origin = new(-7.0f, 0.0f, 4.0f);
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4 - row; column++)
                {
                    Vector3 position = origin + new Vector3((column - (3 - row) * 0.5f) * 0.82f, 0.4f + row * 0.8f, 0.0f);
                    Actor crate = AddBody($"Crate {row}.{column}", _cube, _red, position, 0.8f);
                    crate.GetComponent<ColliderShape>()!.Size = new Vector3(0.8f, 0.8f, 0.8f);
                }
            }

            Actor ball = AddBody("Ball", _sphere, _blue, origin + new Vector3(0.0f, 0.5f, -6.0f), 1.0f);
            ColliderShape sphere = ball.GetComponent<ColliderShape>()!;
            sphere.Shape = ColliderPrimitive.Sphere;
            sphere.Radius = 0.5f;
            ball.GetComponent<RigidBody>()!.Mass = 4.0f;
            ball.AddComponent<Launcher>();
            Debug.Log($"[Project] SampleGame physics: {_actors.Count} actors ({(Physics.IsAvailable ? Physics.BackendName : "no physics backend")})");
        }

        [GameShutdown]
        public static void Shutdown()
        {
            foreach (Actor actor in _actors)
                actor.Destroy();
            _actors.Clear();
        }

        private static Actor AddBody(string name, AssetReference model, AssetReference material, Vector3 position, float size)
        {
            Actor actor = Track(Actor.Create(name));
            Transform transform = actor.AddTransform();
            transform.LocalPosition = position;
            transform.LocalScale = new Vector3(size, size, size);
            MeshRenderer renderer = actor.AddComponent<MeshRenderer>();
            renderer.Model = model;
            renderer.Material = material;
            actor.AddComponent<ColliderShape>();
            actor.AddComponent<RigidBody>();
            return actor;
        }

        private static Actor Track(Actor actor)
        {
            _actors.Add(actor);
            return actor;
        }
    }

    // Pushes its rigid body forward for Thrust seconds at the fixed rate, then lets it roll. Logs the first contact with
    // each actor it touches.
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
            if (_touched.Add(other.Value) && ActorRegistry.TryGet(other, out Actor? actor))
                Debug.Log($"[Project] Ball hit {actor.Name} at {contact.Point}");
        }
    }
}
