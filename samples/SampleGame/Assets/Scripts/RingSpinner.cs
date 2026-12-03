using xg;

namespace SampleGame
{
    // Actor parenting example. Put it on a parent actor: during play it walks the direct children with
    // ActorTree.GetChildren and spins each one around its own Y axis. Children keep their pose relative to the parent,
    // so moving the parent moves the whole ring. See "Tower Ring" (five Tower archetype actors) in Scenes/Showcase.
    [ComponentIcon("Rotate", Color = "#E0A040")]
    [ComponentDescription("Put it on the parent of a ring of actors. During play it spins every direct child around the child's own Y axis. With Alternate on, every second child turns the other way.")]
    [RequireComponent(typeof(Transform))]
    public sealed class RingSpinner : Component, IComponentUpdate<RingSpinner>
    {
        [NotchTags("deg/s")]
        [Tooltip("Degrees per second around each child's local Y axis")]
        public float Speed = 90.0f;

        [Tooltip("Every second child turns the other way")]
        public bool Alternate = true;

        private readonly List<ActorID> _children = new();

        public static void OnUpdate(RingSpinner component, float deltaTime)
        {
            ActorTree.GetChildren(component.ActorID, component._children);
            for (int i = 0; i < component._children.Count; i++)
            {
                if (!Transform.Exists(component._children[i]))
                    continue;
                float speed = component.Alternate && i % 2 == 1 ? -component.Speed : component.Speed;
                Transform transform = Transform.Of(component._children[i]);
                transform.LocalRotation = SampleMath.TurnY(transform.LocalRotation, speed * deltaTime);
            }
        }
    }
}
