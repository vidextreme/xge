using xg;
using xg.math;

namespace SampleGame
{
    // What one pigeon knows about another. Alarm is 1 next to the ball and fades to 0.
    public struct Bird
    {
        public Vector3 Position;
        public Vector3 Velocity;
        public float Alarm;
    }

    // The flock of Scenes/PigeonSquare. It makes the pigeons when play starts. Every frame Sense copies where the ball and
    // all pigeons are, sorted into the cells of a grid, and the pigeons ask Steer about their neighbours. They only ever
    // read this copy, never each other, so it doesn't matter who thinks first.
    //
    // The scene's Dispatch Graph (Dispatch/PigeonSquare) sets the order: Gameplay (Sense), then AI (Pigeon.Think) next to
    // Wings (PigeonWings.Flap) on all cores, then Animation (Pigeon.Move), and Followers (ScareRing.Follow) after physics.
    [ComponentIcon("Game")]
    [ComponentDescription("Makes a flock of pigeons when play starts, and tells each one about its neighbours and the ball.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Flock : Component
    {
        [Tooltip("What scares them (drag the ball here from the Hierarchy)")]
        public ComponentRef<Transform> Ball = new();

        [Tooltip("How many pigeons it makes")]
        public int Count = 15000;

        [NotchTags("m")]
        [Tooltip("From the middle of the square to its edge")]
        public float HalfSize = 36.0f;

        [NotchTags("m")]
        [Tooltip("The fountain in the middle, which they walk around")]
        public float FountainRadius = 4.0f;

        [NotchTags("m")]
        [Tooltip("How close the ball may come")]
        public float ScareDistance = 5.0f;

        [AssetType("mesh")]
        public AssetReference Mesh;

        [AssetType("material")]
        public AssetReference Dark;

        [AssetType("material")]
        public AssetReference Light;

        // How far a pigeon looks. The cells of the grid are as big, so it finds everyone in its own cell and the 8 around it.
        private const float Reach = 1.1f;
        private const float PersonalSpace = 0.5f;
        private const float AlarmLostPerPigeon = 0.2f;

        private readonly List<Pigeon> _pigeons = new();
        private Bird[] _birds = [];
        private int[] _cellStart = [];
        private int _cells;
        private Vector3 _ball;

        // How many pigeons took off since play started. Only TakeOff changes it.
        public int TakeOffs { get; private set; }

        // Pigeons call this from many threads with Dispatch.Call, which keeps the calls until Animation runs on the main
        // thread. So a plain ++ is safe here.
        [DispatchGroup("Animation")]
        public static void TakeOff(Flock flock) => flock.TakeOffs++;

        [Tick, DispatchGroup("Gameplay")]
        private void Sense(float dt)
        {
            if (_pigeons.Count == 0)
                MakePigeons();
            if (Ball.Value is { } ball)
                _ball = ball.Position;
            SortIntoCells();
        }

        // The push of the neighbours, the fountain and the square's edge on a pigeon. alarm is what it hears: 1 when it sees
        // the ball, less for every pigeon the news went through.
        public Vector3 Steer(in Bird me, out float alarm)
        {
            float pushX = 0.0f, pushZ = 0.0f, headingX = 0.0f, headingZ = 0.0f, middleX = 0.0f, middleZ = 0.0f;
            int neighbours = 0;
            alarm = 0.0f;
            int column = Cell(me.Position.x), row = Cell(me.Position.z);
            for (int z = Math.Max(row - 1, 0); z <= Math.Min(row + 1, _cells - 1); z++)
            {
                int first = _cellStart[z * _cells + Math.Max(column - 1, 0)];
                int last = _cellStart[z * _cells + Math.Min(column + 1, _cells - 1) + 1];
                for (int i = first; i < last; i++)
                {
                    ref readonly Bird other = ref _birds[i];
                    float x = me.Position.x - other.Position.x;
                    float z2 = me.Position.z - other.Position.z;
                    float squared = x * x + z2 * z2;
                    if (squared is >= Reach * Reach or < 1.0e-8f)
                        continue;
                    float distance = MathF.Sqrt(squared);
                    if (distance < PersonalSpace)
                    {
                        float push = (PersonalSpace - distance) / (PersonalSpace * distance);
                        pushX += x * push;
                        pushZ += z2 * push;
                    }
                    headingX += other.Velocity.x;
                    headingZ += other.Velocity.z;
                    middleX -= x;
                    middleZ -= z2;
                    alarm = MathF.Max(alarm, other.Alarm - AlarmLostPerPigeon);
                    neighbours++;
                }
            }

            Vector3 steer = new(pushX * 6.0f, 0.0f, pushZ * 6.0f);
            if (neighbours > 0)
            {
                float share = 1.0f / neighbours;
                steer.x += (headingX * share - me.Velocity.x) * 0.6f + middleX * share * 0.4f;
                steer.z += (headingZ * share - me.Velocity.z) * 0.6f + middleZ * share * 0.4f;
            }
            return steer + Avoid(me.Position, ref alarm);
        }

        private Vector3 Avoid(Vector3 position, ref float alarm)
        {
            Vector3 push = default;
            float x = position.x - _ball.x, z = position.z - _ball.z;
            float distance = MathF.Sqrt(x * x + z * z);
            if (distance < ScareDistance)
                alarm = 1.0f;
            if (distance < ScareDistance * 2.0f && alarm > 0.0f)
            {
                float away = 14.0f / MathF.Max(distance, 0.5f);
                push.x += x * away;
                push.z += z * away;
            }

            float middle = MathF.Sqrt(position.x * position.x + position.z * position.z);
            if (middle < FountainRadius && position.y < 2.0f)
            {
                float outward = 10.0f * (FountainRadius - middle) / MathF.Max(middle, 0.1f);
                push.x += position.x * outward;
                push.z += position.z * outward;
            }

            push.x -= 5.0f * MathF.CopySign(MathF.Max(MathF.Abs(position.x) - HalfSize, 0.0f), position.x);
            push.z -= 5.0f * MathF.CopySign(MathF.Max(MathF.Abs(position.z) - HalfSize, 0.0f), position.z);
            return push;
        }

        private int Cell(float coordinate) =>
            Math.Clamp((int)((coordinate + HalfSize) / Reach) + 1, 0, _cells - 1);

        private int CellOf(Vector3 position) => Cell(position.z) * _cells + Cell(position.x);

        // Counts the pigeons of every cell, then puts each one in its cell's part of the array.
        private void SortIntoCells()
        {
            _cells = (int)(HalfSize * 2.0f / Reach) + 3;
            if (_cellStart.Length != _cells * _cells + 1)
                _cellStart = new int[_cells * _cells + 1];
            if (_birds.Length != _pigeons.Count)
                _birds = new Bird[_pigeons.Count];

            Array.Clear(_cellStart);
            foreach (Pigeon pigeon in _pigeons)
                _cellStart[CellOf(pigeon.State.Position)]++;
            for (int cell = 1; cell < _cellStart.Length; cell++)
                _cellStart[cell] += _cellStart[cell - 1];
            for (int i = _pigeons.Count - 1; i >= 0; i--)
            {
                Bird bird = _pigeons[i].State;
                _birds[--_cellStart[CellOf(bird.Position)]] = bird;
            }
        }

        private void MakePigeons()
        {
            Actor.DestroyChildren();
            Random random = new(1);
            for (int i = 0; i < Count; i++)
            {
                float angle = random.NextSingle() * MathF.Tau;
                float distance = FountainRadius + (HalfSize - FountainRadius) * MathF.Sqrt(random.NextSingle());
                Actor actor = Actor.Create("Pigeon", Actor);
                actor.AddTransform();
                MeshRenderer look = actor.AddComponent<MeshRenderer>();
                look.Model = Mesh;
                look.Material = i % 3 == 0 ? Light : Dark;
                Pigeon pigeon = new();
                PigeonWings wings = new(random.NextSingle());
                actor.AddComponent(wings);
                pigeon.Join(this, wings, new Vector3(MathF.Cos(angle) * distance, 0.0f, MathF.Sin(angle) * distance), random.NextSingle());
                actor.AddComponent(pigeon);
                _pigeons.Add(pigeon);
            }
            Debug.Log($"[Project] {Count} pigeons in the square");
        }
    }
}
