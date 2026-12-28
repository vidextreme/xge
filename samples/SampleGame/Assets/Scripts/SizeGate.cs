using xg;
using xg.math;

namespace SampleGame
{
    // Opens for a ball that is big enough. The actor is the trigger in front of the door. Children: "Door" (its collider
    // needs a kinematic Rigid Body to move), and the lamps "Red", "Amber" and "Green", which show how far the ball is from
    // the size it needs. Once open it stays open.
    [ComponentIcon("Scale", Color = "#C08A5B")]
    [ComponentDescription("Slides its child \"Door\" away for a ball that is big enough. The lamps Red, Amber and Green show how close it is.")]
    [RequireComponent(typeof(ColliderShape))]
    public sealed class SizeGate : Component, IComponentUpdate<SizeGate>, IComponentFixedUpdate<SizeGate>, IPhysicsContacts
    {
        [NotchTags("m")]
        [Tooltip("The ball's diameter that opens it")]
        public float Needed = 1.4f;

        [Tooltip("Where the door slides, from its place in the scene")]
        public Vector3 Slide = new(0.0f, -4.0f, 0.0f);

        [NotchTags("s")]
        public float Duration = 1.2f;

        [Tooltip("The amber lamp is on from this share of the needed size")]
        public float Close = 0.8f;

        public AudioEvent OpenSound;
        public AudioEvent LockedSound;

        private static readonly string[] _lamps = { "Red", "Amber", "Green" };

        private static readonly List<SizeGate> _all = new();

        private int _lit = -1;
        private bool _isOpen;
        private float _moved;
        private Vector3? _closedAt;
        private ActorID? _ball;

        // The smallest gate that is still closed, or null.
        public static SizeGate? Next()
        {
            SizeGate? next = null;
            foreach (SizeGate gate in _all)
                if (!gate._isOpen && gate.Actor.ActiveInHierarchy && (next is null || gate.Needed < next.Needed))
                    next = gate;
            return next;
        }

        public static void OnUpdate(SizeGate self, float deltaTime)
        {
            float size = StickyBall.Current?.Diameter ?? 0.0f;
            bool fits = size >= self.Needed;
            self.Light(fits || self._isOpen ? 2 : size >= self.Needed * self.Close ? 1 : 0);
            if (self._isOpen || !fits || self._ball is null)
                return;
            self._isOpen = true;
            self.OpenSound.Play(self.Actor);
            Debug.Log($"[Project] Gate {self.Actor.Name} opens at {size:0.00} m");
        }

        public static void OnFixedUpdate(SizeGate self, float fixedDeltaTime)
        {
            if (!self._isOpen || self._moved >= 1.0f || self.Actor.FindID("Door") is not { } id)
                return;
            Transform door = Transform.Of(id);
            self._closedAt ??= door.LocalPosition;
            self._moved = MathF.Min(self._moved + fixedDeltaTime / MathF.Max(self.Duration, 0.01f), 1.0f);
            float eased = self._moved * self._moved * (3.0f - 2.0f * self._moved);
            door.LocalPosition = self._closedAt.Value + self.Slide * eased;
        }

        private void Light(int lamp)
        {
            if (_lit == lamp)
                return;
            _lit = lamp;
            for (int i = 0; i < _lamps.Length; i++)
                if (Actor.FindID(_lamps[i]) is { } id)
                    ActorTree.SetActive(id, i == lamp);
        }

        public void OnTriggerEnter(in PhysicsContact contact, ActorID other)
        {
            if (RollingBall.Of(other) is null)
                return;
            _ball = other;
            float size = StickyBall.Current?.Diameter ?? 0.0f;
            if (_isOpen || size >= Needed)
                return;
            LockedSound.Play(Actor);
            BallHUD.Say($"Too small: {MathF.Max(Needed - size, 0.01f):0.00} m to go");
            Debug.Log($"[Project] Gate {Actor.Name} needs {Needed:0.00} m, the ball has {size:0.00} m");
        }

        public void OnTriggerExit(in PhysicsContact contact, ActorID other)
        {
            if (_ball == other)
                _ball = null;
        }

        protected override void OnAttached() => _all.Add(this);

        protected override void OnDetached() => _all.Remove(this);
    }
}
