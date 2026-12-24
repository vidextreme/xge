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

        private bool _reached;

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
    }
}
