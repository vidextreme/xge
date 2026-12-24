using xg;

namespace SampleGame
{
    // A big trigger below the course: the ball goes back to its last checkpoint with everything it holds. Loose pieces that
    // fall in are switched off.
    [ComponentIcon("Transform", Color = "#C04A4A")]
    [ComponentDescription("Sends the ball back to its last checkpoint.")]
    [RequireComponent(typeof(ColliderShape))]
    public sealed class FallZone : Component, IPhysicsContacts
    {
        public void OnTriggerEnter(in PhysicsContact contact, ActorID other)
        {
            if (RollingBall.Of(other) is { } ball)
                ball.Respawn();
            else if (ActorRegistry.TryGet(other, out Actor? actor) && actor.HasComponent<Sticky>())
                ActorTree.SetActive(other, false);
        }
    }
}
