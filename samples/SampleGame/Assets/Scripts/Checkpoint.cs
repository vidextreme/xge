using xg;
using xg.math;

namespace SampleGame
{
    // A trigger that remembers where the ball comes back to. Its child "On" (a lamp, a light) is switched off in the scene
    // and turns on when the ball passes. Growing makes the ball's body anew, which can enter a trigger twice, so it acts
    // once.
    [ComponentIcon("Star", Color = "#5BC27A")]
    [ComponentDescription("The ball comes back here after a fall. Turns its child \"On\" on.")]
    [RequireComponent(typeof(ColliderShape))]
    public sealed class Checkpoint : Component, IPhysicsContacts, IDrawGizmos
    {
        [Tooltip("Where the ball stands when it comes back, from this actor")]
        public Vector3 Place;

        public AudioEvent Sound;

        private bool _reached;

        public void OnTriggerEnter(in PhysicsContact contact, ActorID other)
        {
            if (_reached || RollingBall.Of(other) is not { } ball || Transform is not { } transform)
                return;
            _reached = true;
            ball.SetCheckpoint(transform.Position + transform.Rotation * Place);
            if (Actor.FindID("On") is { } lamp)
                ActorTree.SetActive(lamp, true);
            Sound.Play(Actor);
            BallHUD.Say("Checkpoint!");
            Debug.Log($"[Project] Checkpoint {Actor.Name}");
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (Transform is not { } transform)
                return;
            Vector3 place = transform.Position + transform.Rotation * Place;
            Gizmos.Color = new Color(0.36f, 0.76f, 0.48f, context.IsSelected ? 1.0f : 0.4f);
            Gizmos.DrawLine(place, place + new Vector3(0.0f, 1.0f, 0.0f));
        }
    }
}
