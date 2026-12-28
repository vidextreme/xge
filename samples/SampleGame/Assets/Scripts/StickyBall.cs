using xg;
using xg.math;

namespace SampleGame
{
    // Makes a ball pick up every Sticky thing it is big enough for, and grow by its volume. A hard hit knocks the last few
    // off again. The original is only switched off and a copy of its look rides on the ball, because Stop switches actors
    // back on and removes spawned ones, but can't undo a new parent.
    // The child actor "Core" is the visible ball: it grows with the collider without scaling what sticks to it.
    [ComponentIcon("Star", Color = "#E0794A")]
    [ComponentDescription("Picks up Sticky things that are small enough and grows by them. A hard hit knocks some off.")]
    [RequireComponent(typeof(RigidBody))]
    [RequireComponent(typeof(ColliderShape))]
    public sealed class StickyBall : Component, IComponentUpdate<StickyBall>, IComponentFixedUpdate<StickyBall>, IPhysicsContacts
    {
        [Tooltip("The biggest thing it can pick up, as a share of its own diameter")]
        public float Reach = 0.6f;

        [Tooltip("How much of a thing's volume it grows by")]
        public float GrowthRate = 1.5f;

        [NotchTags("m/s")]
        [Tooltip("Hitting a wall or an obstacle at least this fast knocks things off. Landings don't")]
        public float KnockSpeed = 5.5f;

        [Tooltip("How many things a hard hit knocks off")]
        public int KnockCount = 3;

        public AudioEvent PickupSound;
        public AudioEvent BumpSound;
        public AudioEvent KnockSound;

        private const float SphereVolume = 4.0f / 3.0f * MathF.PI;
        private const float BumpSpeed = 2.0f;

        private struct Piece
        {
            public Actor Copy;
            public ActorID Original;
            public float Volume;
            public float Size;
            public ColliderShapeData Collider;
        }

        private struct Flying
        {
            public RigidBody Body;
            public Vector3 Velocity;
            public int Steps;
        }

        private static StickyBall? _current;

        private readonly List<Piece> _pieces = new();
        private readonly List<Flying> _flying = new();
        private readonly Vector3[] _velocities = new Vector3[3];
        private int _velocityIndex;
        private float _startRadius;
        private float _density;
        private float _volume;
        private int _seen = -1;
        private int _rebuild;
        private Vector3 _keptVelocity;
        private Vector3 _keptSpin;
        private float _time;
        private float _nextKnock;

        // The ball in play, for whoever needs its size (gates, lamps).
        public static StickyBall? Current => _current is { IsAttached: true } ball && ball.Actor.ActiveInHierarchy ? ball : null;

        public float Diameter => (GetComponent<ColliderShape>()?.Radius ?? 0.0f) * 2.0f;

        public int Count => _pieces.Count;

        public static void OnUpdate(StickyBall self, float deltaTime)
        {
            _current = self;
            self._time += deltaTime;
            if (self._startRadius == 0.0f)
                self.Begin();
            if (self._seen != Sticky.Version)
                self.UpdateFits();
            foreach (Sticky sticky in Sticky.All)
                if (sticky.Delay > 0.0f)
                    sticky.Delay -= deltaTime;
        }

        public static void OnFixedUpdate(StickyBall self, float fixedDeltaTime)
        {
            if (self.GetComponent<RigidBody>() is not { } body)
                return;
            self.KeepSpeed(body);
            self._velocities[self._velocityIndex] = body.Velocity;
            self._velocityIndex = (self._velocityIndex + 1) % self._velocities.Length;
            for (int i = self._flying.Count - 1; i >= 0; i--)
            {
                Flying piece = self._flying[i];
                if (++piece.Steps < 2)
                {
                    self._flying[i] = piece;
                    continue;
                }
                if (piece.Body.IsAttached)
                    piece.Body.Velocity = piece.Velocity;
                self._flying.RemoveAt(i);
            }
        }

        private void Begin()
        {
            _startRadius = GetComponent<ColliderShape>()!.Radius;
            _volume = SphereVolume * MathF.Pow(_startRadius, 3.0f);
            _density = GetComponent<RigidBody>()!.Mass / _volume;
        }

        // A new radius makes physics build a new body, at rest. The step after that gives it its speed back.
        private void KeepSpeed(RigidBody body)
        {
            if (_rebuild == 2)
            {
                _keptVelocity = body.Velocity;
                _keptSpin = body.AngularVelocity;
                _rebuild = 1;
            }
            else if (_rebuild == 1)
            {
                body.Velocity = _keptVelocity;
                body.AngularVelocity = _keptSpin;
                _rebuild = 0;
            }
        }

        private void Resize()
        {
            float radius = MathF.Cbrt(_volume / SphereVolume);
            ColliderShape shape = GetComponent<ColliderShape>()!;
            if (Transform is { } transform && radius > shape.Radius)
                transform.Position += new Vector3(0.0f, radius - shape.Radius, 0.0f);
            shape.Radius = radius;
            GetComponent<RigidBody>()!.Mass = _density * _volume;
            if (_rebuild == 0)
                _rebuild = 2;
            if (Actor.FindID("Core") is { } core)
            {
                float d = 2.0f * (_startRadius + (radius - _startRadius) * 0.85f);
                Transform.Of(core).LocalScale = new Vector3(d, d, d);
            }
            UpdateFits();
        }

        private void UpdateFits()
        {
            _seen = Sticky.Version;
            float biggest = Diameter * Reach;
            foreach (Sticky sticky in Sticky.All)
                if (sticky.Actor.ActiveInHierarchy)
                    sticky.SetFits(sticky.EffectiveSize <= biggest);
        }

        public void OnTriggerEnter(in PhysicsContact contact, ActorID other)
        {
            if (StickyOf(other) is { } sticky)
                PickUp(sticky);
        }

        public void OnContactBegin(in PhysicsContact contact, ActorID other)
        {
            if (StickyOf(other) is { } sticky && sticky.EffectiveSize <= Diameter * Reach)
            {
                PickUp(sticky);
                return;
            }
            float speed = 0.0f;
            foreach (Vector3 velocity in _velocities)
                speed = MathF.Max(speed, Vector3.Dot(velocity, contact.Normal));
            if (speed < BumpSpeed)
                return;
            Audio.Play(BumpSound, AudioPlayOptions.At(Actor) with { Volume = Math.Clamp(speed / KnockSpeed, 0.2f, 1.0f) });
            bool wall = MathF.Abs(contact.Normal.y) < 0.7f;
            if (wall && speed >= KnockSpeed && _pieces.Count > 0 && _time >= _nextKnock)
                KnockOff(contact.Normal);
        }

        private static Sticky? StickyOf(ActorID id) =>
            ActorRegistry.TryGet(id, out Actor? actor) && actor.ActiveInHierarchy ? actor.GetComponent<Sticky>() : null;

        private void PickUp(Sticky sticky)
        {
            if (_startRadius == 0.0f || sticky.Delay > 0.0f || Transform is not { } ball)
                return;
            Transform from = Transform.Of(sticky.ActorID);
            Quaternion toBall = ball.Rotation.Inverse();
            Vector3 way = from.Position - ball.Position;
            Vector3 direction = way.Length() > 0.001f ? way.Normalized() : new Vector3(0.0f, 1.0f, 0.0f);

            Actor copy = CopyLook(sticky.ActorID, Actor);
            copy.Transform!.SetLocal(toBall * (direction * GetComponent<ColliderShape>()!.Radius), toBall * from.Rotation, from.LocalScale);
            float volume = sticky.Volume * GrowthRate;
            _pieces.Add(new Piece
            {
                Copy = copy,
                Original = sticky.ActorID,
                Volume = volume,
                Size = sticky.EffectiveSize,
                Collider = ComponentData.Get<ColliderShapeData>(sticky.ActorID),
            });
            (sticky.Sound.IsNone ? PickupSound : sticky.Sound).Play(Actor);
            ActorTree.SetActive(sticky.ActorID, false);
            _volume += volume;
            Resize();
            Debug.Log($"[Project] Ball picked up {copy.Name}: {_pieces.Count} thing(s), {Diameter:0.00} m");
        }

        // The actor's mesh renderers as a new actor under parent, children included, without colliders or scripts.
        private static Actor CopyLook(ActorID source, Actor? parent)
        {
            Actor copy = Actor.Create(ActorTree.GetName(source), parent);
            Transform from = Transform.Of(source);
            copy.AddTransform().SetLocal(from.LocalPosition, from.LocalRotation, from.LocalScale);
            if (ComponentData.TryGet(source, out MeshRendererData look))
            {
                copy.AddComponent<MeshRenderer>();
                ComponentData.Get<MeshRendererData>(copy.ID) = look;
            }
            List<ActorID> children = new();
            ActorTree.GetChildren(source, children);
            foreach (ActorID child in children)
                if (ActorTree.IsActiveSelf(child))
                    CopyLook(child, copy);
            return copy;
        }

        private void KnockOff(Vector3 hit)
        {
            _nextKnock = _time + 1.0f;
            int count = Math.Min(KnockCount, _pieces.Count);
            for (int i = 0; i < count; i++)
            {
                Piece piece = _pieces[^1];
                _pieces.RemoveAt(_pieces.Count - 1);
                _volume -= piece.Volume;
                Throw(piece, hit, i);
            }
            Resize();
            KnockSound.Play(Actor);
            BallHUD.Say(count == 1 ? "1 thing lost" : $"{count} things lost");
            Debug.Log($"[Project] Ball lost {count} thing(s): {_pieces.Count} left, {Diameter:0.00} m");
        }

        private void Throw(in Piece piece, Vector3 hit, int index)
        {
            Transform from = piece.Copy.Transform!;
            Vector3 out_ = (from.Position - Transform!.Position).Normalized();
            Actor loose = CopyLook(piece.Copy.ID, null);
            loose.Transform!.SetLocal(from.Position + out_ * piece.Size, from.Rotation, from.LocalScale);
            loose.AddComponent<ColliderShape>();
            ref ColliderShapeData collider = ref ComponentData.Get<ColliderShapeData>(loose.ID);
            collider = piece.Collider;
            collider.Flags &= ~ColliderFlags.Trigger;
            RigidBody body = loose.AddComponent<RigidBody>();
            body.Mass = MathF.Max(piece.Volume * _density, 0.05f);
            loose.AddComponent(new Sticky { Size = piece.Size, Delay = 1.5f });
            float side = (index - 1) * 1.5f;
            Vector3 velocity = hit * -3.0f + out_ * 2.0f + new Vector3(hit.z * side, 4.0f, -hit.x * side);
            _flying.Add(new Flying { Body = body, Velocity = velocity });
            piece.Copy.Destroy();
        }

        protected override void OnDetached()
        {
            if (_current == this)
                _current = null;
        }
    }
}
