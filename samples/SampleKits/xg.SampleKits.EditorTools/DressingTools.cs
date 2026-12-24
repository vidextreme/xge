using xg;
using xg.editor;
using xg.math;

namespace xg.SampleKits.EditorTools
{
    // Buttons for placing many small things: Drop to Ground stands them on the collider below, Randomize makes copies look
    // less like copies.
    public static class DressingTools
    {
        private const float SearchDistance = 1000.0f;
        private const float SizeChange = 0.15f;

        [ToolButton("Drop to Ground", Category = "Sample Kits", Group = "Level", Icon = "Move", Priority = 10,
            Validate = nameof(HasActors), Tooltip = "Move the selected actors down until they stand on the collider below them")]
        public static void DropToGround()
        {
            int moved = 0;
            List<PhysicsHit> hits = new();
            foreach (ActorID actor in Selection.Actors.Where(Transform.Exists))
            {
                Transform transform = Transform.Of(actor);
                float half = HalfHeight(actor, transform);
                Physics.RaycastAll(transform.Position + new Vector3(0.0f, half, 0.0f), new Vector3(0.0f, -1.0f, 0.0f), hits, SearchDistance);
                foreach (PhysicsHit hit in hits)
                {
                    if (IsInside(hit.Actor, actor) || Selection.Actors.Any(a => a != actor && IsInside(hit.Actor, a)))
                        continue;
                    Vector3 position = transform.Position;
                    position.y = hit.Point.y + half;
                    transform.Position = position;
                    moved++;
                    break;
                }
            }
            Debug.Log($"[SampleKits] {moved} of {Selection.Actors.Count} actor(s) stand on the ground");
        }

        [ToolButton("Randomize", Category = "Sample Kits", Group = "Level", Icon = "Rotate", Priority = 11,
            Validate = nameof(HasActors), Tooltip = "Turn the selected actors by a random angle and change their size a little")]
        public static void Randomize()
        {
            foreach (ActorID actor in Selection.Actors.Where(Transform.Exists))
            {
                Transform transform = Transform.Of(actor);
                float half = HalfHeight(actor, transform);
                float size = 1.0f + (Random.Shared.NextSingle() * 2.0f - 1.0f) * SizeChange;
                transform.LocalRotation = Transform.FromEuler(new Vector3(0.0f, Random.Shared.NextSingle() * 360.0f, 0.0f)) * transform.LocalRotation;
                transform.LocalScale = transform.LocalScale * size;
                transform.Position += new Vector3(0.0f, half * (size - 1.0f), 0.0f);
            }
            Debug.Log($"[SampleKits] Randomized {Selection.Actors.Count} actor(s)");
        }

        [ToolValidator]
        public static ToolUsability HasActors() => Selection.Actors.Any(Transform.Exists) ? ToolUsability.Usable : ToolUsability.Unusable;

        private static bool IsInside(ActorID actor, ActorID root)
        {
            for (ActorID? a = actor; a is { } id; a = ActorTree.GetParent(id))
                if (id == root)
                    return true;
            return false;
        }

        // Half the height of the actor's collider, turned with it. Without one, of a built-in mesh, which is a metre big.
        private static float HalfHeight(ActorID actor, Transform transform)
        {
            Vector3 size = new(1.0f, 1.0f, 1.0f);
            if (ComponentData.TryGet(actor, out ColliderShapeData shape))
            {
                float d = shape.Radius * 2.0f;
                size = shape.Shape switch
                {
                    ColliderPrimitive.Box => shape.Size,
                    ColliderPrimitive.Sphere => new Vector3(d, d, d),
                    _ => new Vector3(d, shape.Height, d),
                };
            }
            Vector3 scale = transform.World.Scale;
            if (shape.Shape == ColliderPrimitive.Sphere && ComponentData.Has<ColliderShapeData>(actor))
                return size.y * MathF.Abs(scale.y) * 0.5f;
            Quaternion rotation = transform.Rotation;
            float x = (rotation * new Vector3(1.0f, 0.0f, 0.0f)).y * size.x * scale.x;
            float y = (rotation * new Vector3(0.0f, 1.0f, 0.0f)).y * size.y * scale.y;
            float z = (rotation * new Vector3(0.0f, 0.0f, 1.0f)).y * size.z * scale.z;
            return (MathF.Abs(x) + MathF.Abs(y) + MathF.Abs(z)) * 0.5f;
        }
    }
}
