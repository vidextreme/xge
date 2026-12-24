using xg;
using xg.math;

namespace SampleGame
{
    // Something the ball can pick up once it is big enough; until then it is an obstacle. StickyBall does the work: it
    // reads the look (mesh renderers, children included) and the size from here. A collider that fits becomes a trigger,
    // so the ball rolls over the thing without bouncing off it first.
    [ComponentIcon("Star", Color = "#F0B23C")]
    [ComponentDescription("Can be picked up by a Sticky Ball that is big enough.")]
    [RequireComponent(typeof(ColliderShape))]
    public sealed class Sticky : Component
    {
        [NotchTags("m")]
        [Tooltip("How big it counts. 0 = the longest side of its collider")]
        public float Size;

        [Tooltip("Played when it is picked up. None = the ball's own sound")]
        public AudioEvent Sound;

        // Pieces knocked off the ball can't be picked up again right away.
        [HideInInspector]
        public float Delay;

        private static readonly List<Sticky> _all = new();

        public static IReadOnlyList<Sticky> All => _all;

        // Goes up when the list changes, so the ball knows when to look again.
        public static int Version { get; private set; }

        public float EffectiveSize
        {
            get
            {
                if (Size > 0.0f)
                    return Size;
                Vector3 extent = Extent();
                return MathF.Max(extent.x, MathF.Max(extent.y, extent.z));
            }
        }

        public float Volume
        {
            get
            {
                Vector3 e = Extent();
                float box = e.x * e.y * e.z;
                return GetComponent<ColliderShape>()?.Shape == ColliderPrimitive.Box ? box : box * MathF.PI / 6.0f;
            }
        }

        private Vector3 Extent()
        {
            if (GetComponent<ColliderShape>() is not { } shape || Transform is not { } transform)
                return default;
            Vector3 scale = transform.LocalScale;
            float d = shape.Radius * 2.0f;
            Vector3 size = shape.Shape switch
            {
                ColliderPrimitive.Box => shape.Size,
                ColliderPrimitive.Sphere => new Vector3(d, d, d),
                _ => new Vector3(d, shape.Height, d),
            };
            return new Vector3(size.x * MathF.Abs(scale.x), size.y * MathF.Abs(scale.y), size.z * MathF.Abs(scale.z));
        }

        // Rigid bodies stay solid: as triggers they would fall through the floor.
        internal void SetFits(bool fits)
        {
            if (GetComponent<ColliderShape>() is { } shape && !ComponentData.Has<RigidBodyData>(ActorID) && shape.IsTrigger != fits)
                shape.IsTrigger = fits;
        }

        protected override void OnAttached()
        {
            _all.Add(this);
            Version++;
        }

        protected override void OnDetached()
        {
            _all.Remove(this);
            Version++;
        }
    }
}
