using xg;
using xg.math;

namespace SampleGame
{
    // What one fish knows about another. Kind is the school it belongs to.
    public struct Swimmer
    {
        public Vector3 Position;
        public Vector3 Velocity;
        public int Kind;
    }

    // The fish of Scenes/FishAndShark: three schools, each on its own way around the reef. It makes the fish when play
    // starts. Every frame Sense copies where the shark and all fish are, sorted into the cells of a grid, and the fish ask
    // Steer where to go. They only ever read this copy, never each other. Flock does the same for pigeons on the ground.
    //
    // The scene's Dispatch Graph (Dispatch/FishAndShark) sets the order: Hunt (Shark.Swim, Sense), then AI (Fish.Think) next
    // to Tails (FishTail.Wag) on all cores, then Animation (Fish.Move).
    [ComponentIcon("Game")]
    [ComponentDescription("Makes three schools of fish when play starts, and tells each fish about its neighbours and the shark.")]
    [RequireComponent(typeof(Transform))]
    public sealed class School : Component
    {
        public const int Kinds = 3;

        [Tooltip("What they flee from (drag the shark here from the Hierarchy)")]
        public ComponentRef<Transform> Shark = new();

        [Tooltip("How many fish it makes")]
        public int Count = 9000;

        [NotchTags("m")]
        [Tooltip("From the middle of the reef to the edge of the water they use")]
        public float HalfSize = 20.0f;

        [NotchTags("m")]
        public float Depth = 17.0f;

        [NotchTags("m")]
        [Tooltip("How close the shark may come")]
        public float ScareDistance = 6.0f;

        [AssetType("mesh")]
        public AssetReference Mesh;

        [AssetType("material")]
        public AssetReference First;

        [AssetType("material")]
        public AssetReference Second;

        [AssetType("material")]
        public AssetReference Third;

        // How far a fish looks. The cells of the grid are as big, so it finds everyone in its own cell and the 26 around it.
        private const float Reach = 1.2f;
        private const float PersonalSpace = 0.65f;

        // In a crowd a fish looks at every second or third neighbour of a row of cells, so dense schools stay affordable.
        private const int LooksPerRow = 8;

        private readonly List<Fish> _fish = new();
        private readonly Vector3[] _leads = new Vector3[Kinds];
        private Swimmer[] _swimmers = [];
        private int[] _cellStart = [];
        private int _cells;
        private int _layers;
        private Vector3 _shark;
        private float _clock;

        // Where a school is heading now.
        public Vector3 LeadOf(int kind) => _leads[kind];

        [Tick, DispatchGroup("Hunt")]
        private void Sense(float dt)
        {
            if (_fish.Count == 0)
                MakeFish();
            _clock += dt;
            for (int kind = 0; kind < Kinds; kind++)
                _leads[kind] = Path(kind, _clock);
            if (Shark.Value is { } shark)
                _shark = shark.Position;
            SortIntoCells();
        }

        // Where a fish wants to go. fear is 1 next to the shark and 0 out of its reach.
        public Vector3 Steer(in Swimmer me, out float fear)
        {
            float pushX = 0.0f, pushY = 0.0f, pushZ = 0.0f;
            float headingX = 0.0f, headingY = 0.0f, headingZ = 0.0f;
            float middleX = 0.0f, middleY = 0.0f, middleZ = 0.0f;
            int friends = 0;
            int column = Cell(me.Position.x), row = Cell(me.Position.z), layer = Layer(me.Position.y);
            int firstColumn = Math.Max(column - 1, 0), lastColumn = Math.Min(column + 1, _cells - 1);
            for (int y = Math.Max(layer - 1, 0); y <= Math.Min(layer + 1, _layers - 1); y++)
            {
                for (int z = Math.Max(row - 1, 0); z <= Math.Min(row + 1, _cells - 1); z++)
                {
                    int line = (y * _cells + z) * _cells;
                    int first = _cellStart[line + firstColumn];
                    int last = _cellStart[line + lastColumn + 1];
                    int step = 1 + (last - first) / LooksPerRow;
                    for (int i = first; i < last; i += step)
                    {
                        ref readonly Swimmer other = ref _swimmers[i];
                        float awayX = me.Position.x - other.Position.x;
                        float awayY = me.Position.y - other.Position.y;
                        float awayZ = me.Position.z - other.Position.z;
                        float squared = awayX * awayX + awayY * awayY + awayZ * awayZ;
                        if (squared is >= Reach * Reach or < 1.0e-8f)
                            continue;
                        if (squared < PersonalSpace * PersonalSpace)
                        {
                            float distance = MathF.Sqrt(squared);
                            float push = step * (PersonalSpace - distance) / (PersonalSpace * distance);
                            pushX += awayX * push;
                            pushY += awayY * push;
                            pushZ += awayZ * push;
                        }
                        if (other.Kind != me.Kind)
                            continue;
                        headingX += other.Velocity.x;
                        headingY += other.Velocity.y;
                        headingZ += other.Velocity.z;
                        middleX -= awayX;
                        middleY -= awayY;
                        middleZ -= awayZ;
                        friends++;
                    }
                }
            }

            Vector3 steer = new Vector3(pushX, pushY, pushZ) * 9.0f;
            if (friends > 0)
            {
                float share = 1.0f / friends;
                steer += (new Vector3(headingX, headingY, headingZ) * share - me.Velocity) * 1.6f;
                steer += new Vector3(middleX, middleY, middleZ) * (share * 0.8f);
            }
            Vector3 lead = _leads[me.Kind] - me.Position;
            steer += lead * (1.6f / MathF.Max(lead.Length(), 2.0f));
            return steer + Avoid(me.Position, out fear);
        }

        private Vector3 Avoid(Vector3 position, out float fear)
        {
            Vector3 away = position - _shark;
            float distance = MathF.Max(away.Length(), 0.1f);
            fear = Math.Clamp(1.0f - distance / ScareDistance, 0.0f, 1.0f);
            Vector3 push = away * (45.0f * fear / distance);
            push.x -= 4.0f * MathF.CopySign(MathF.Max(MathF.Abs(position.x) - HalfSize, 0.0f), position.x);
            push.z -= 4.0f * MathF.CopySign(MathF.Max(MathF.Abs(position.z) - HalfSize, 0.0f), position.z);
            push.y += 6.0f * (MathF.Max(1.5f - position.y, 0.0f) - MathF.Max(position.y - Depth, 0.0f));
            return push;
        }

        private Vector3 Path(int kind, float time)
        {
            float t = time * 0.16f + kind * MathF.Tau / Kinds;
            return new Vector3(MathF.Sin(t) * HalfSize * 0.75f, Depth * (0.5f + 0.25f * MathF.Sin(t * 1.7f + kind)), MathF.Cos(t * 1.3f) * HalfSize * 0.75f);
        }

        private int Cell(float coordinate) => Math.Clamp((int)((coordinate + HalfSize) / Reach) + 1, 0, _cells - 1);

        private int Layer(float height) => Math.Clamp((int)(height / Reach), 0, _layers - 1);

        private int CellOf(Vector3 position) =>
            (Layer(position.y) * _cells + Cell(position.z)) * _cells + Cell(position.x);

        // Counts the fish of every cell, then puts each one in its cell's part of the array.
        private void SortIntoCells()
        {
            _cells = (int)(HalfSize * 2.0f / Reach) + 3;
            _layers = (int)(Depth / Reach) + 2;
            int count = _cells * _cells * _layers + 1;
            if (_cellStart.Length != count)
                _cellStart = new int[count];
            if (_swimmers.Length != _fish.Count)
                _swimmers = new Swimmer[_fish.Count];

            Array.Clear(_cellStart);
            foreach (Fish fish in _fish)
                _cellStart[CellOf(fish.State.Position)]++;
            for (int cell = 1; cell < _cellStart.Length; cell++)
                _cellStart[cell] += _cellStart[cell - 1];
            for (int i = _fish.Count - 1; i >= 0; i--)
            {
                Swimmer swimmer = _fish[i].State;
                _swimmers[--_cellStart[CellOf(swimmer.Position)]] = swimmer;
            }
        }

        private void MakeFish()
        {
            Actor.DestroyChildren();
            Random random = new(1);
            for (int i = 0; i < Count; i++)
            {
                int kind = i % Kinds;
                Vector3 spread = new(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
                Actor actor = Actor.Create("Fish", Actor);
                actor.AddTransform();
                MeshRenderer look = actor.AddComponent<MeshRenderer>();
                look.Model = Mesh;
                look.Material = kind == 0 ? First : kind == 1 ? Second : Third;
                Fish fish = new();
                FishTail tail = new(random.NextSingle());
                actor.AddComponent(tail);
                fish.Join(this, tail, kind, Path(kind, 0.0f) + spread * 10.0f, random.NextSingle());
                actor.AddComponent(fish);
                _fish.Add(fish);
            }
            Debug.Log($"[Project] {Count} fish around the reef");
        }
    }
}
