using xg;

namespace SampleGame
{
    // The end of a level: a trigger that switches its child "On" on (lamps and lights) and tells the GameRunner, which
    // goes to the next level if there is one.
    [ComponentIcon("Star", Color = "#F0D03C")]
    [ComponentDescription("Ends the level when the ball gets here.")]
    [RequireComponent(typeof(ColliderShape))]
    public sealed class Goal : Component, IPhysicsContacts
    {
        [Tooltip("Which level this is, from 1. The next one comes from the DLCFun kit's list")]
        public int Level = 1;

        public AudioEvent Sound;

        private static Goal? _current;

        private bool _reached;

        // The goal of the level in play.
        public static Goal? Current => _current is { IsAttached: true } goal ? goal : null;

        public void OnTriggerEnter(in PhysicsContact contact, ActorID other)
        {
            if (_reached || RollingBall.Of(other) is null)
                return;
            _reached = true;
            if (Actor.FindID("On") is { } lamps)
                ActorTree.SetActive(lamps, true);
            Sound.Play(Actor);
            GameRunner.FinishLevel(Level);
        }

        protected override void OnAttached() => _current = this;

        protected override void OnDetached()
        {
            if (_current == this)
                _current = null;
        }
    }
}
