using xg;
using xg.math;

namespace SampleGame
{
    // The ring on the ground around the ball: pigeons inside it fly off, and it jumps when they do. Follow runs in the group
    // Followers, after physics has moved the ball, so the ring is always exactly around it. Move Followers to Before Physics
    // in the Dispatch Graph and the ring trails behind.
    [ComponentIcon("Game")]
    [ComponentDescription("A ring of blocks that stays around a ball and jumps when pigeons of a Flock take off.")]
    [RequireComponent(typeof(Transform))]
    public sealed class ScareRing : Component
    {
        [Tooltip("What it stays around (drag the ball here from the Hierarchy)")]
        public ComponentRef<Transform> Ball = new();

        [Tooltip("The pigeons it watches (drag the Flock here from the Hierarchy)")]
        public ComponentRef<Flock> Flock = new();

        public int Blocks = 40;

        [AssetType("mesh")]
        public AssetReference Mesh;

        [AssetType("material")]
        public AssetReference Material;

        private int _seen;
        private float _jump;
        private bool _made;

        [Tick, DispatchGroup("Followers")]
        private void Follow(float dt)
        {
            if (Transform is not { } transform || Ball.Value is not { } ball || Flock.Value is not { } flock)
                return;
            if (!_made)
                MakeBlocks(flock.ScareDistance);
            _jump = MathF.Min(_jump + (flock.TakeOffs - _seen) * 0.02f, 1.0f) * MathF.Exp(-4.0f * dt);
            _seen = flock.TakeOffs;
            Vector3 place = ball.Position;
            float wide = 1.0f + _jump * 0.08f;
            transform.SetLocal(new Vector3(place.x, 0.0f, place.z), Quaternion.Identity, new Vector3(wide, 1.0f + _jump * 5.0f, wide));
        }

        private void MakeBlocks(float radius)
        {
            _made = true;
            for (int i = 0; i < Blocks; i++)
            {
                float angle = i * 360.0f / Blocks;
                Quaternion turn = Transform.FromEuler(new Vector3(0.0f, angle, 0.0f));
                Actor block = Actor.Create("Block", Actor);
                block.AddTransform().SetLocal(turn.Forward() * radius + new Vector3(0.0f, 0.05f, 0.0f), turn, new Vector3(0.4f, 0.1f, 0.12f));
                MeshRenderer look = block.AddComponent<MeshRenderer>();
                look.Model = Mesh;
                look.Material = Material;
            }
        }
    }
}
